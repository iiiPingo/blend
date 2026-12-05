using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    enum PickerMode { Pick, Ask, Rename }
    enum PickerChoice { None, Picked, Remember, Renamed, NoAsk }

    // Search AniList, pick the anime. Three uses:
    //   Pick:   choose an anime (Fix matches > Change, confirming before the first tracker sync)
    //   Ask:    the pop-up when AniSkip can't tell which anime a folder is: rename, remember, not now, don't ask again
    //   Rename: the rename tool: pick, choose one name format for every episode, preview, confirm
    sealed class AnimePickerForm : Form
    {
        readonly float s;
        readonly AniSkipService svc;
        readonly Settings st;
        string folder;
        PickerMode mode;
        readonly TextBox search = new TextBox();
        readonly ListView results = new ListView();
        readonly Label message = new Label(), status = new Label(), renameHead = new Label();
        readonly TextBox titleBox = new TextBox();
        readonly ComboBox formatBox = new ComboBox(), padBox = new ComboBox();
        readonly ListView preview = new ListView();
        readonly FlowLayoutPanel buttons = new FlowLayoutPanel();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 450 };
        readonly Font fBody, fSmall, fBtn;
        CancellationTokenSource searchCts;
        List<JikanCandidate> found = new List<JikanCandidate>();
        List<RenameRow> rows = new List<RenameRow>();
        bool applied, filling;

        public PickerChoice Choice { get; private set; }
        public JikanCandidate Picked { get; private set; }
        public Action<string, string> Moved;          // a file was renamed: old, new (resume, queue)
        public Action BeforeRename, AfterRename;      // let go of the playing file, then pick it up again

        int S(float v) => (int)Math.Round(v * s);

        public AnimePickerForm(float scale, AniSkipService service, Settings settings, string folder, PickerMode mode, string text = null, JikanCandidate current = null)
        {
            s = scale; svc = service; st = settings; this.folder = folder; this.mode = mode;
            fBody = Theme.Ui(9.5f, s); fSmall = Theme.Ui(8.75f, s); fBtn = Theme.UiSemi(9.25f, s);
            Text = mode == PickerMode.Rename ? "Identify and rename episodes" : "Which anime is this?";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            KeyPreview = true;

            message.Text = text ?? (mode == PickerMode.Ask
                ? "Blend couldn't identify this anime, so it can't look up skip times. Search for it below."
                : "Search for the anime in " + FolderName + ".");
            Style(message, fBody, Theme.Text);
            message.AutoEllipsis = false;   // sized to its text in Layout_
            Style(status, fSmall, Theme.Dim);
            Style(renameHead, fSmall, Theme.Sub);
            renameHead.Text = "Name every episode as";

            search.Font = fBody; search.BackColor = Theme.Card; search.ForeColor = Theme.Text; search.BorderStyle = BorderStyle.FixedSingle;
            search.TextChanged += (o, e) => { debounce.Stop(); debounce.Start(); };
            debounce.Tick += (o, e) => { debounce.Stop(); RunSearch(); };

            List(results, fBody);
            results.HeaderStyle = ColumnHeaderStyle.None;
            results.Columns.Add("Anime", S(330));
            results.Columns.Add("Details", S(170));
            results.SelectedIndexChanged += (o, e) => OnPick();
            results.DoubleClick += (o, e) => { if (mode == PickerMode.Pick && Selected != null) Finish(PickerChoice.Picked); };

            titleBox.Font = fBody; titleBox.BackColor = Theme.Card; titleBox.ForeColor = Theme.Text; titleBox.BorderStyle = BorderStyle.FixedSingle;
            titleBox.TextChanged += (o, e) => Rebuild();
            foreach (var cb in new[] { formatBox, padBox }) { cb.DropDownStyle = ComboBoxStyle.DropDownList; cb.Font = fBody; cb.FlatStyle = FlatStyle.Flat; cb.BackColor = Theme.Card; cb.ForeColor = Theme.Text; }
            formatBox.Items.AddRange(EpisodeRename.Formats.Select(EpisodeRename.Label).ToArray());
            padBox.Items.AddRange(new object[] { "2 digits (01)", "3 digits (001)" });
            formatBox.SelectedIndex = Array.IndexOf(EpisodeRename.Formats, st.RenameFormat);
            padBox.SelectedIndex = st.RenamePad == 3 ? 1 : 0;
            // one choice for every episode: picking a format rebuilds the whole preview, and becomes the default next time
            formatBox.SelectedIndexChanged += (o, e) => { st.RenameFormat = EpisodeRename.Formats[Math.Max(0, formatBox.SelectedIndex)]; st.Save(); Rebuild(); };
            padBox.SelectedIndexChanged += (o, e) => { st.RenamePad = padBox.SelectedIndex == 1 ? 3 : 2; st.Save(); Rebuild(); };

            List(preview, fSmall);
            preview.CheckBoxes = true;
            preview.Columns.Add("Now", S(250));
            preview.Columns.Add("New name", S(250));
            preview.Columns.Add("", S(200));
            preview.ItemChecked += (o, e) =>
            {
                if (filling || !(e.Item.Tag is RenameRow r)) return;
                r.Include = e.Item.Checked;
                e.Item.SubItems[2].Text = r.Status;
                UpdateButtons();
            };

            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.BackColor = Theme.Bg;
            Controls.AddRange(new Control[] { message, search, results, status, renameHead, titleBox, formatBox, padBox, preview, buttons });

            if (current != null) { found = new List<JikanCandidate> { current }; Fill(); results.Items[0].Selected = true; }
            search.Text = current?.Name ?? FirstQuery();
            // a folder, or a file meaning its folder, dropped anywhere on the rename window renames that folder instead
            foreach (var c in new Control[] { this }.Concat(Controls.Cast<Control>()))
            {
                c.AllowDrop = true;
                c.DragEnter += (o, e) => e.Effect = mode == PickerMode.Rename && !applied && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
                c.DragDrop += (o, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] p && p.Length > 0) DropPath(p[0]); };
            }
            Layout_();
        }

        // what to search for first: the files' title, else the folder's name
        string FirstQuery()
        {
            var first = EpisodeRename.Videos(folder).FirstOrDefault();
            string q = first != null ? AniSkipService.Query(AniSkipService.ParseFileName(first)) : "";
            return q.Trim().Length > 0 ? q : AniSkipService.IsGenericFolder(folder) ? "" : FolderName;   // never search "Downloads"
        }

        public string Folder => folder;
        public string Anchor { get; set; }   // the file the window was opened for, or null (decides the pick's scope and the ticks in a mixed folder)
        public string RenameFolder { get; private set; }   // the folder a rename or Undo is changing, for BeforeRename
        public void UndoForTest() => UndoRename();
        public bool MessageFitsForTest => !message.AutoEllipsis && message.Height >= MessageHeight();

        public bool DropPath(string path)
        {
            if (mode != PickerMode.Rename || applied || string.IsNullOrEmpty(path)) return false;
            string dir = Directory.Exists(path) ? path : File.Exists(path) ? Path.GetDirectoryName(path) : null;
            if (dir == null) return false;
            if (EpisodeRename.Videos(dir).Count == 0) { status.Text = "No video files in " + dir + "."; return false; }
            folder = dir;
            Anchor = File.Exists(path) ? path : null;
            message.Text = "Search for the anime in " + FolderName + ".";
            found = new List<JikanCandidate>();
            Fill();
            filling = true; titleBox.Text = ""; filling = false;
            rows = new List<RenameRow>();
            ShowRows();
            search.Text = FirstQuery();
            debounce.Stop();
            RunSearch();
            return true;
        }

        string FolderName => Path.GetFileName(folder.TrimEnd('\\')) is string n && n.Length > 0 ? n : folder;

        JikanCandidate Selected => results.SelectedItems.Count > 0 ? results.SelectedItems[0].Tag as JikanCandidate : null;

        void Style(Label l, Font f, Color c) { l.Font = f; l.ForeColor = c; l.BackColor = Theme.Bg; l.AutoEllipsis = true; }

        // the message wraps to as many lines as it needs, never cut off with "..."
        int MessageHeight(int width = -1) => Math.Max(S(40), TextRenderer.MeasureText(message.Text, message.Font, new Size(width < 0 ? message.Width : width, 0), TextFormatFlags.WordBreak).Height);

        void List(ListView l, Font f)
        {
            l.View = View.Details; l.FullRowSelect = true; l.MultiSelect = false; l.HideSelection = false;
            l.Font = f; l.BackColor = Theme.Card; l.ForeColor = Theme.Text; l.BorderStyle = BorderStyle.FixedSingle;
        }

        // ---------------------------------------------------------------- layout: the rename part shows only in Rename mode
        void Layout_()
        {
            bool ren = mode == PickerMode.Rename;
            int w = S(ren ? 760 : 560), x = S(16), inner = w - 2 * S(16), y = S(14);
            message.SetBounds(x, y, inner, MessageHeight(inner)); y += message.Height + S(2);
            search.SetBounds(x, y, inner, S(26)); y += S(32);
            results.SetBounds(x, y, inner, S(ren ? 150 : 210)); y += results.Height + S(4);
            status.SetBounds(x, y, inner, S(20)); y += S(24);
            foreach (var c in new Control[] { renameHead, titleBox, formatBox, padBox, preview }) c.Visible = ren;
            if (ren)
            {
                renameHead.SetBounds(x, y, inner, S(18)); y += S(20);
                titleBox.SetBounds(x, y, inner - S(340), S(26));
                formatBox.SetBounds(titleBox.Right + S(8), y, S(190), S(26));
                padBox.SetBounds(formatBox.Right + S(8), y, S(134), S(26)); y += S(34);
                preview.SetBounds(x, y, inner, S(230)); y += preview.Height + S(8);
                preview.Columns[0].Width = inner * 34 / 100; preview.Columns[1].Width = inner * 34 / 100; preview.Columns[2].Width = inner * 30 / 100;
            }
            // the buttons wrap onto more rows when they don't fit one (the pop-up's four never do): size the row to them
            buttons.Width = inner;
            MakeButtons();
            int bh = Math.Max(S(40), buttons.GetPreferredSize(new Size(inner, 0)).Height);
            buttons.SetBounds(x, y, inner, bh); y += bh + S(4);
            ClientSize = new Size(w, y + S(6));
        }

        Button Btn(string text, bool primary, Action click)
        {
            var b = new Button
            {
                Text = text, Font = fBtn, FlatStyle = FlatStyle.Flat, AutoSize = true, MinimumSize = new Size(S(82), S(32)),
                BackColor = primary ? Theme.Accent : Theme.CardHi, ForeColor = primary ? Theme.Ink : Theme.Text, Cursor = Cursors.Hand,
                Margin = new Padding(S(6), 0, 0, S(6)), Padding = new Padding(S(6), 0, S(6), 0),
            };
            b.FlatAppearance.BorderColor = Theme.Hairline;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.MouseOverBackColor = primary ? Theme.AccentHover : Theme.CardHover;
            b.Click += (o, e) => Log.Safe(click);
            b.Tag = click;
            return b;
        }

        Button primaryBtn, rememberBtn, undoBtn;

        void MakeButtons()
        {
            buttons.Controls.Clear();
            switch (mode)
            {
                case PickerMode.Pick:
                    buttons.Controls.Add(primaryBtn = Btn("Use this anime", true, () => Finish(PickerChoice.Picked)));
                    buttons.Controls.Add(Btn("Cancel", false, () => Finish(PickerChoice.None)));
                    break;
                case PickerMode.Ask:
                    buttons.Controls.Add(primaryBtn = Btn("Rename all episodes in this folder", true, () => { mode = PickerMode.Rename; Text = "Identify and rename episodes"; Layout_(); Rebuild(); CenterToParent_(); }));
                    buttons.Controls.Add(rememberBtn = Btn("Just remember this folder is this anime", false, Remember));
                    buttons.Controls.Add(Btn("Not now", false, () => Finish(PickerChoice.None)));
                    buttons.Controls.Add(Btn("Don't ask again for this folder", false, () => Finish(PickerChoice.NoAsk)));
                    break;
                default:
                    buttons.Controls.Add(primaryBtn = Btn(applied ? "Close" : "Rename", true, () => { if (applied) Finish(Choice); else ApplyRename(); }));
                    if (!applied) buttons.Controls.Add(Btn("Cancel", false, () => Finish(PickerChoice.None)));
                    if (!applied) buttons.Controls.Add(rememberBtn = Btn("Just remember this folder", false, Remember));
                    buttons.Controls.Add(undoBtn = Btn("Undo last rename", false, UndoRename));
                    break;
            }
            UpdateButtons();
        }

        void CenterToParent_()
        {
            var host = Owner != null ? Owner.Bounds : Screen.FromControl(this).WorkingArea;
            Location = new Point(host.X + (host.Width - Width) / 2, Math.Max(host.Y, host.Y + (host.Height - Height) / 2));
        }

        void UpdateButtons()
        {
            bool has = Selected != null;
            if (rememberBtn != null) rememberBtn.Enabled = has;
            if (primaryBtn != null) primaryBtn.Enabled = mode == PickerMode.Rename ? applied || has && rows.Any(r => r.CanRename) : has;
            if (undoBtn != null) undoBtn.Enabled = EpisodeRename.CanUndo(Paths.RenameUndo);
        }

        // ---------------------------------------------------------------- searching
        async void RunSearch()
        {
            searchCts?.Cancel();
            var cts = searchCts = new CancellationTokenSource();
            string q = search.Text;
            if (string.IsNullOrWhiteSpace(q)) return;
            status.Text = "Searching AniList...";
            var list = await svc.SearchAsync(q, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            if (list == null) { status.Text = "Couldn't reach AniList. Check the connection and type again."; return; }
            var keep = Selected;
            found = list;
            if (keep != null && !found.Any(c => c.AniListId == keep.AniListId && c.MalId == keep.MalId)) found.Insert(0, keep);
            Fill();
            status.Text = found.Count == 0 ? "No anime found. Try another spelling or the Japanese title." : "Pick the right one. Seasons and parts are separate entries.";
            int i = keep == null ? -1 : found.FindIndex(c => c.AniListId == keep.AniListId && c.MalId == keep.MalId);
            if (i >= 0) results.Items[i].Selected = true;
        }

        public void SetResultsForTest(List<JikanCandidate> list, int pick)
        {
            if (!results.IsHandleCreated) { var _ = Handle; _ = results.Handle; }   // selection needs a real list view
            found = list; Fill();
            if (pick >= 0) results.Items[pick].Selected = true;
        }

        void Fill()
        {
            results.BeginUpdate();
            results.Items.Clear();
            foreach (var c in found)
            {
                var item = new ListViewItem(c.Name) { Tag = c };
                item.SubItems.Add(c.Detail);
                results.Items.Add(item);
            }
            results.EndUpdate();
            UpdateButtons();
        }

        void OnPick()
        {
            var c = Selected;
            if (c != null && mode == PickerMode.Rename || c != null && mode == PickerMode.Ask) { filling = true; titleBox.Text = c.Name; filling = false; }
            Rebuild();
        }

        // ---------------------------------------------------------------- renaming
        public List<RenameRow> Rows => rows;

        void Rebuild()
        {
            if (mode != PickerMode.Rename || applied) { UpdateButtons(); return; }
            var was = rows.GroupBy(r => r.OldPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Include, StringComparer.OrdinalIgnoreCase);
            rows = Selected == null || string.IsNullOrWhiteSpace(titleBox.Text) ? new List<RenameRow>()
                : EpisodeRename.Plan(EpisodeRename.Videos(folder), titleBox.Text, EpisodeRename.Formats[Math.Max(0, formatBox.SelectedIndex)], st.RenamePad);
            var tick = DefaultTick();
            foreach (var r in rows) r.Include = was.TryGetValue(r.OldPath, out bool inc) ? inc : tick(r.OldPath);
            ShowRows();
        }

        // which files start ticked: all in a one-show folder; in a mixed one only those with the opened file's title; none on the Desktop or in Downloads
        Func<string, bool> DefaultTick()
        {
            if (AniSkipService.IsDropFolder(folder)) return _ => false;
            if (!AniSkipService.IsMixedFolder(folder)) return _ => true;
            string t = Anchor != null && AnimeFolderStore.FolderOf(Anchor).Equals(AnimeFolderStore.Norm(folder), StringComparison.OrdinalIgnoreCase) ? AniSkipService.ParseFileName(Anchor).Title : "";
            return p => AniSkipService.SameTitle(AniSkipService.ParseFileName(p).Title, t);
        }

        void ShowRows()
        {
            filling = true;
            preview.BeginUpdate();
            preview.Items.Clear();
            foreach (var r in rows)
            {
                var item = new ListViewItem(Path.GetFileName(r.OldPath)) { Tag = r, Checked = r.Include && r.Flag == RenameFlag.None };
                item.SubItems.Add(r.NewPath != null ? Path.GetFileName(r.NewPath) : "");
                item.SubItems.Add(r.Status);
                if (r.Flag != RenameFlag.None || r.Result != null && !r.Done) item.ForeColor = r.Flag == RenameFlag.Same ? Theme.Dim : Theme.Red;
                preview.Items.Add(item);
            }
            preview.EndUpdate();
            filling = false;
            if (rows.Count == 0 && Selected != null) status.Text = "No video files in this folder.";
            UpdateButtons();
        }

        void ApplyRename()
        {
            var todo = rows.Where(r => r.CanRename).ToList();
            if (todo.Count == 0 || Selected == null) return;
            if (MessageBox.Show(this, "Rename " + todo.Count + " file" + (todo.Count > 1 ? "s" : "") + " in " + FolderName + "?\n\nEach file keeps its format and subtitles. Undo last rename puts the names back.",
                "Rename episodes", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            RenameFolder = folder;
            BeforeRename?.Invoke();
            try { EpisodeRename.Apply(rows, Moved, Paths.RenameUndo); }
            finally
            {
                // the folder (or, in a mixed folder, the renamed files' title) is this anime now, whatever the filenames say
                Picked = Selected;
                var done = rows.Where(r => r.Done).ToList();
                string file = done.FirstOrDefault(r => string.Equals(r.OldPath, Anchor, StringComparison.OrdinalIgnoreCase))?.NewPath ?? done.FirstOrDefault()?.NewPath ?? Anchor;
                svc.Override(folder, Picked, file);
                applied = true;
                Choice = PickerChoice.Renamed;
                AfterRename?.Invoke();
            }
            int ok = rows.Count(r => r.Done), bad = todo.Count - ok;
            status.Text = "Renamed " + ok + " file" + (ok == 1 ? "" : "s") + (bad > 0 ? ", " + bad + " left as is (see the list)" : "") + ".";
            ShowRows();
            MakeButtons();
        }

        void UndoRename()
        {
            RenameFolder = EpisodeRename.UndoFolder(Paths.RenameUndo) ?? folder;
            BeforeRename?.Invoke();
            int back;
            int failed;
            try { back = EpisodeRename.Undo(Paths.RenameUndo, Moved, out failed); }
            finally { AfterRename?.Invoke(); }
            status.Text = "Put back " + back + " file name" + (back == 1 ? "" : "s") + (failed > 0 ? "; " + failed + " couldn't be (renamed or in use since)" : "") + ".";
            applied = false;
            if (Choice == PickerChoice.Renamed) Choice = PickerChoice.None;
            Layout_();
            Rebuild();
        }

        void Remember()
        {
            if (Selected == null) return;
            svc.Override(folder, Selected, Anchor);
            Picked = Selected;
            Finish(PickerChoice.Remember);
        }

        void Finish(PickerChoice c)
        {
            if (c == PickerChoice.Picked) { if (Selected == null) return; Picked = Selected; }
            if (c == PickerChoice.NoAsk) svc.Folders?.SetNoAsk(folder);
            Choice = c;
            DialogResult = c == PickerChoice.None ? DialogResult.Cancel : DialogResult.OK;
            Close();
        }

        // test seam: press a button by its text
        public void PressForTest(string text) { var b = buttons.Controls.OfType<Button>().First(x => x.Text == text); if (b.Enabled) ((Action)b.Tag)(); }
        public IEnumerable<string> ButtonTexts => buttons.Controls.OfType<Button>().Select(b => b.Text);
        // every button whose whole box shows inside the window (the pop-up once cut three of its four off)
        public IEnumerable<string> FullyShownButtonsForTest()
        {
            buttons.PerformLayout();
            return buttons.Controls.OfType<Button>().Where(b => b.Left >= 0 && b.Top >= 0 && b.Right <= buttons.Width && b.Bottom <= buttons.Height && buttons.Bottom <= ClientSize.Height).Select(b => b.Text);
        }
        public void SetFormatForTest(NameFormat f) => formatBox.SelectedIndex = Array.IndexOf(EpisodeRename.Formats, f);
        public string TitleText { get => titleBox.Text; set => titleBox.Text = value; }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); debounce.Stop(); search.Focus(); search.SelectAll(); RunSearch(); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Finish(applied ? Choice : PickerChoice.None); return true; }
            if (keyData == Keys.Down && search.Focused && results.Items.Count > 0) { results.Focus(); results.Items[0].Selected = true; return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { debounce.Dispose(); searchCts?.Cancel(); fBody.Dispose(); fSmall.Dispose(); fBtn.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
