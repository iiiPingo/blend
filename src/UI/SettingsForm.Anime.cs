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

        IEnumerable<Group> AnimeGroups(string page)
        {
            if (page == "anime")
            {
                yield return Card("Rename episodes",
                    Pick("renameformat", "Name format", () => EpisodeRename.Label(st.RenameFormat)),
                    Segments("renamepad", "Episode digits", 64, () => st.RenamePad == 3 ? "3" : "2", Pair("2", "01"), Pair("3", "001")),
                    Note(() => "One format for every episode in the folder. Each file keeps its own format (.mkv stays .mkv) and its subtitles, resume spot and watched tick. Nothing is renamed until you confirm."),
                    Toggle_("foldermenu", "Add to the folder right-click menu", "\"Identify and rename episodes with Blend\" (Show more options on Windows 11)"),
                    Buttons(new Button_ { Key = "renamefolder", Text = "Rename a folder (with Undo)...", Enabled = () => Anime != null }));
                yield return Card("Identify anime",
                    Note(() => "Blend reads the anime from the filename, or from what you picked for its folder. Pick the anime by hand in Tracking > Fix matches, or from the right-click menu while it plays (Anime)."),
                    Buttons(new Button_ { Key = "noaskreset", Text = "Reset folders I said no to", Enabled = () => Anime?.Folders?.NoAskCount > 0 }));
                yield break;
            }

            var lists = Card("Lists");
            if (Trackers != null)
                foreach (var t in Trackers.Trackers)
                {
                    string site = t.Site;
                    lists.Rows.Add(Toggle_("track" + site, t.Name, t.Connected ? "Connected: updates your " + t.Name + " list" : "Not connected", () => !t.Connected));
                    lists.Rows.Add(t.Connected ? Buttons(Btn("track:disconnect:" + site, "Disconnect " + t.Name)) : Buttons(Btn("track:connect:" + site, "Connect " + t.Name + "...", true)));
                }
            lists.Rows.Add(Note(() => "Each site needs your own free app registration; Connect shows how. Tokens stay on this PC, encrypted for your Windows account."));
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
                fix.Rows.Add(Note(() => line));
                fix.Rows.Add(Buttons(Btn("fm:change:" + i, f.Anime == null ? "Pick anime..." : "Change..."), new Button_ { Key = "fm:reset:" + i, Text = "Reset", Enabled = () => f.Anime != null }));
            }
            fix.Rows.Add(Buttons(new Button_ { Key = "fm:add", Text = "Add folder...", Enabled = () => Anime != null }));
            yield return fix;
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

        // ---------------------------------------------------------------- connecting a list
        // MAL's "Create ID" form, field by field, with the values Blend's sign-in code uses
        static string MalSteps() =>
            "Link MyAnimeList. Blend only needs the Client ID: with App Type \"" + MalTracker.AppType + "\" there is no Client Secret.\n\n" +
            "1. Open https://myanimelist.net/apiconfig (MAL > Account Settings > API) and press Create ID.\n\n" +
            "2. Fill in the form:\n" +
            "- App Name: any name, for example Blend (your name).\n" +
            "- App Type: " + MalTracker.AppType + ". Not web: web asks for a secret that a desktop app can't keep safe.\n" +
            "- App Description: copy the sentence below (50 to 500 characters, no special characters).\n" +
            "- App Redirect URL: exactly " + MalTracker.RedirectUrl + " (copy it below). Not the example in the form.\n" +
            "- Homepage URL: https://github.com/iiiPingo/blend\n" +
            "- App Logo URL, Privacy Policy URL, Terms of Use URL: leave empty.\n" +
            "- Commercial / Non-Commercial: non-commercial.\n" +
            "- Name / Company Name: your own name.\n" +
            "- Purpose of Use: the hobbyist option, not professional.\n" +
            "- API License and Developer Agreement: read it and tick the box yourself.\n\n" +
            "3. Press Submit, then Edit on your new app. Copy its Client ID into the Client ID box below. Keep it private: don't post it or show it in screenshots.\n\n" +
            "4. Press Open sign-in page, then Allow. The browser goes to " + MalTracker.RedirectUrl + "/?code=... and shows an error page: that is expected. " +
            "Copy the whole address from the address bar into the last box and press Connect. Settings > Tracking then shows MAL as connected.\n\n" +
            "Common problems:\n" +
            "- An error about the redirect: the App Redirect URL isn't exactly " + MalTracker.RedirectUrl + ".\n" +
            "- MAL asks for a secret: the App Type is web. Make a new ID with type " + MalTracker.AppType + ".\n" +
            "- The sign-in page says the client is invalid: the Client ID was copied with a space or only in part.";

        // AniList's "Create New Application", for the pin method Blend uses (the token is shown on AniList's page)
        static string AniListSteps() =>
            "Link AniList. Blend only needs the Client ID; it never uses the Client Secret.\n\n" +
            "1. While signed in to AniList, open https://anilist.co/settings/developer and press Create New Application.\n\n" +
            "2. Name: any name, for example Blend (your name). Applications can't be deleted on AniList, so pick a sensible name.\n\n" +
            "3. Redirect URL: exactly " + AniListTracker.RedirectUrl + " (copy it below). Press Save.\n\n" +
            "4. AniList shows a Client ID (a number) and a Client Secret. Copy only the Client ID into the Client ID box below. Keep the secret private.\n\n" +
            "5. Press Open sign-in page, then approve. AniList shows a long token: copy all of it into the Token box and press Connect. Blend checks it with AniList before saving it.\n\n" +
            "The token lasts one year. AniList can't renew it, so after a year Blend says the sign-in expired: connect again here.\n\n" +
            "Common problems:\n" +
            "- AniList shows an error instead of the token: the Redirect URL isn't exactly " + AniListTracker.RedirectUrl + ".\n" +
            "- The secret was pasted instead of the Client ID (the Client ID is the short number).\n" +
            "- The token was copied with spaces or only in part.";

        public Action<Form> ConnectShownForTest { get; set; }
        public Action<string> CopyTextForTest { get; set; }
        public void ConnectForTest(Tracker t) => ConnectTracker(t);

        void ConnectTracker(Tracker t)
        {
            bool al = t is AniListTracker;
            string devUrl = al ? "https://anilist.co/settings/developer" : "https://myanimelist.net/apiconfig";
            string verifier = MalTracker.NewVerifier();
            using (var dlg = new Form
            {
                Text = "Connect " + t.Name, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                ShowInTaskbar = false, ShowIcon = false, StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.None,
                BackColor = Theme.Bg, ForeColor = Theme.Text, ClientSize = new Size(S(520), S(al ? 600 : 634)), TopMost = TopMost,
            })
            using (var fBody = Theme.Ui(9.25f, s))
            using (var fBtn = Theme.UiSemi(9.25f, s))
            {
                dlg.HandleCreated += (o, e) => Theme.ApplyTitleBar(dlg.Handle);
                Label L(string text, int y, int h, int x = 18, int w = 484) => new Label { Text = text, Font = fBody, ForeColor = Theme.Text, BackColor = Theme.Bg, Location = new Point(S(x), S(y)), Size = new Size(S(w), S(h)) };
                TextBox Box(string text, int y, int x = 18, int w = 484) => new TextBox { Text = text, Font = fBody, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Location = new Point(S(x), S(y)), Width = S(w) };
                Button B(string text, bool primary, int x, int y, int w) => new Button
                {
                    Text = text, Font = fBtn, FlatStyle = FlatStyle.Flat, BackColor = primary ? Theme.Accent : Theme.CardHi, ForeColor = primary ? Theme.Ink : Theme.Text,
                    Location = new Point(S(x), S(y)), Size = new Size(S(w), S(32)), Cursor = Cursors.Hand,
                };
                // the steps, written from the values the sign-in code uses (Trackers.cs)
                var steps = new TextBox
                {
                    Text = (al ? AniListSteps() : MalSteps()).Replace("\n", "\r\n"), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
                    Font = fBody, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Location = new Point(S(18), S(14)), Size = new Size(S(484), S(270)), TabStop = false,
                };
                var extra = new List<Control>();
                int y = 294;
                // a value to type into the site's form, with a Copy button
                void CopyRow(string label, string value)
                {
                    var box = Box(value, y + 20, 18, 392);
                    box.ReadOnly = true;
                    var copy = B("Copy", false, 420, y + 18, 82);
                    copy.Click += (o, e) => Log.Safe(() => { if (CopyTextForTest != null) CopyTextForTest(value); else Clipboard.SetText(value); });
                    extra.AddRange(new Control[] { L(label, y, 18), box, copy });
                    y += 54;
                }
                CopyRow(al ? "Redirect URL" : "App Redirect URL", al ? AniListTracker.RedirectUrl : MalTracker.RedirectUrl);
                if (!al) CopyRow("App Description", MalTracker.Description);
                var link = new LinkLabel { Text = devUrl, Font = fBody, BackColor = Theme.Bg, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover, Location = new Point(S(18), S(y)), Size = new Size(S(484), S(20)) };
                link.LinkClicked += (o, e) => Log.Safe(() => Process.Start(new ProcessStartInfo(devUrl) { UseShellExecute = true }));
                var idLabel = L("Client ID (from step " + (al ? "4" : "3") + ")", y + 26, 18);
                var id = Box(al ? st.AniListClientId : st.MalClientId, y + 46);
                var open = B("Open sign-in page", false, 18, y + 80, 160);
                var pasteLabel = L(al ? "Token (from step 5)" : "Address you were sent to (from step 4)", y + 122, 18);
                var paste = Box("", y + 142);
                var cancel = B("Cancel", false, 330, y + 182, 82);
                var ok = B("Connect", true, 420, y + 182, 82);
                cancel.DialogResult = DialogResult.Cancel;
                open.Click += (o, e) =>
                {
                    string cid = id.Text.Trim();
                    if (cid.Length == 0) { id.Focus(); return; }
                    string url = al ? AniListTracker.SignInUrl(cid) : MalTracker.SignInUrl(cid, verifier);
                    Log.Safe(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
                };
                ok.Click += async (o, e) =>
                {
                    if (dlg.IsDisposed || dlg.Disposing) return;
                    string cid = id.Text.Trim(), got = paste.Text.Trim();
                    if (cid.Length == 0 || got.Length == 0) return;
                    try
                    {
                        dlg.Cursor = Cursors.WaitCursor;
                        if (al)
                        {
                            // the pin page shows the bare token; a pasted redirect address carries it after access_token=
                            int at = got.IndexOf("access_token=", StringComparison.Ordinal);
                            if (at >= 0) { got = got.Substring(at + 13); int amp = got.IndexOf('&'); if (amp >= 0) got = got.Substring(0, amp); }
                            ok.Enabled = false;
                            await ((AniListTracker)t).SignInAsync(got);   // checked with AniList before it is saved
                            if (dlg.IsDisposed || dlg.Disposing || IsDisposed || Disposing) return;
                            st.AniListClientId = cid;
                        }
                        else
                        {
                            var mal = (MalTracker)t;
                            mal.ClientId = cid;
                            string code = MalTracker.CodeFrom(got);
                            if (code == null) { BlendDialog.Show(dlg, "That doesn't look like the address with ?code= in it.", "Connect MAL", MessageBoxButtons.OK, s); return; }
                            ok.Enabled = false;
                            await mal.SignInAsync(code, verifier);
                            if (dlg.IsDisposed || dlg.Disposing || IsDisposed || Disposing) return;
                            st.MalClientId = cid;
                        }
                        dlg.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex)
                    {
                        if (!dlg.IsDisposed && !dlg.Disposing)
                            BlendDialog.Show(dlg, "Couldn't connect: " + ex.Message, "Connect " + t.Name, MessageBoxButtons.OK, s);
                    }
                    finally
                    {
                        if (!dlg.IsDisposed && !dlg.Disposing) { dlg.Cursor = Cursors.Default; ok.Enabled = true; }
                    }
                };
                dlg.Controls.AddRange(new Control[] { steps, link, idLabel, id, open, pasteLabel, paste, cancel, ok });
                dlg.Controls.AddRange(extra.ToArray());
                dlg.CancelButton = cancel;
                if (ConnectShownForTest != null) { ConnectShownForTest(dlg); return; }
                if (dlg.ShowDialog(this) == DialogResult.OK) Applied();
            }
        }
    }
}
