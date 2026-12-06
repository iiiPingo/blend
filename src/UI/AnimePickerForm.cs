using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        float s;
        readonly AniSkipService svc;
        readonly Settings st;
        string folder;
        PickerMode mode;
        readonly TextBox search = new TextBox();
        readonly AnimeResultList results;
        readonly Label message = new Label(), status = new Label(), renameHead = new Label();
        readonly TextBox titleBox = new TextBox();
        readonly PickerDropBtn formatBox, padBox;
        readonly RenamePreviewList preview;
        readonly FlowLayoutPanel buttons = new FlowLayoutPanel();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 450 };
        Font fBody, fSmall;
        Rectangle searchRect, titleRect;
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
            s = scale > 0.25f ? scale : Dpi.Primary;
            svc = service; st = settings; this.folder = folder; this.mode = mode;
            fBody = Theme.Ui(9.5f, s); fSmall = Theme.Ui(8.75f, s);
            results = new AnimeResultList(s);
            formatBox = new PickerDropBtn(s, "picker:format");
            padBox = new PickerDropBtn(s, "picker:pad");
            preview = new RenamePreviewList(s);

            Text = mode == PickerMode.Rename ? "Identify and rename episodes" : "Which anime is this?";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            message.Text = text ?? (mode == PickerMode.Ask
                ? "Blend couldn't identify this anime, so it can't look up skip times. Search for it below."
                : "Search for the anime in " + FolderName + ".");
            Style(message, fBody, Theme.Text);
            message.AutoEllipsis = false;   // sized to its text in Layout_
            Style(status, fSmall, Theme.Dim);
            Style(renameHead, fSmall, Theme.Sub);
            renameHead.Text = "Name every episode as";

            StyleInput(search);
            TextInputs.Enhance(search);
            search.TextChanged += (o, e) => { SyncInputVisibility(search, true); debounce.Stop(); debounce.Start(); Invalidate(); };
            debounce.Tick += (o, e) => { debounce.Stop(); RunSearch(); };

            results.SelectedIndexChanged += (o, e) => OnPick();
            results.ItemActivated += (o, e) => { if (mode == PickerMode.Pick && Selected != null) Finish(PickerChoice.Picked); };

            StyleInput(titleBox);
            TextInputs.Enhance(titleBox);
            titleBox.TextChanged += (o, e) => { SyncInputVisibility(titleBox, mode == PickerMode.Rename); Rebuild(); Invalidate(); };

            formatBox.SetItems(EpisodeRename.Formats.Select(EpisodeRename.Label).ToArray());
            padBox.SetItems(new[] { "2 digits (01)", "3 digits (001)" });
            formatBox.SelectedIndex = Math.Max(0, Array.IndexOf(EpisodeRename.Formats, st.RenameFormat));
            padBox.SelectedIndex = st.RenamePad == 3 ? 1 : 0;
            // one choice for every episode: picking a format rebuilds the whole preview, and becomes the default next time
            formatBox.SelectedIndexChanged += (o, e) => { st.RenameFormat = EpisodeRename.Formats[Math.Max(0, formatBox.SelectedIndex)]; st.Save(); Rebuild(); };
            padBox.SelectedIndexChanged += (o, e) => { st.RenamePad = padBox.SelectedIndex == 1 ? 3 : 2; st.Save(); Rebuild(); };

            preview.RowToggled += (o, e) => { if (!filling) UpdateButtons(); };

            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.WrapContents = true;
            buttons.Padding = Padding.Empty;
            buttons.BackColor = Theme.Bg;
            Controls.AddRange(new Control[] { message, search, results, status, renameHead, titleBox, formatBox, padBox, preview, buttons });

            if (current != null) { found = new List<JikanCandidate> { current }; Fill(); results.SelectedIndex = 0; }
            search.Text = current?.Name ?? FirstQuery();
            SyncInputVisibility(search, true);
            SyncInputVisibility(titleBox, mode == PickerMode.Rename);
            // a folder, or a file meaning its folder, dropped anywhere on the rename window renames that folder instead
            foreach (var c in new Control[] { this }.Concat(Controls.Cast<Control>()))
            {
                c.AllowDrop = true;
                c.DragEnter += (o, e) => e.Effect = mode == PickerMode.Rename && !applied && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
                c.DragDrop += (o, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] p && p.Length > 0) DropPath(p[0]); };
            }
            Layout_();
        }

        void StyleInput(TextBox tb)
        {
            tb.Font = fBody;
            tb.BackColor = Theme.CardSoft;
            tb.ForeColor = Theme.Text;
            tb.BorderStyle = BorderStyle.None;
            tb.GotFocus += (o, e) => { tb.Visible = true; Invalidate(); };
            tb.LostFocus += (o, e) => { SyncInputVisibility(tb, tb == search || mode == PickerMode.Rename); Invalidate(); };
        }

        static void SyncInputVisibility(TextBox tb, bool allowed)
        {
            tb.Visible = allowed && (tb.Text.Length > 0 || tb.Focused);
        }

        void PlaceInput(TextBox tb, Rectangle box, int leftPad)
        {
            int h = tb.PreferredHeight;
            tb.SetBounds(box.X + leftPad, box.Y + (box.Height - h) / 2, Math.Max(S(40), box.Width - leftPad - S(12)), h);
        }

        // what to search for first: the files' title, else the folder's name
        string FirstQuery()
        {
            var first = EpisodeRename.Videos(folder).FirstOrDefault();
            string q = first != null ? AniSkipService.Query(AniSkipService.ParseFileName(first)) : "";
            return q.Trim().Length > 0 ? q : AniSkipService.IsGenericFolder(folder) ? "" : FolderName;   // never search "Downloads"
        }

        public string Folder => folder;
        public new string Anchor { get; set; }   // the file the window was opened for, or null (decides the pick's scope and the ticks in a mixed folder)
        public string RenameFolder { get; private set; }   // the folder a rename or Undo is changing, for BeforeRename
        public Func<string> PlayingPath { get; set; }      // optional: currently playing file path for clearer lock status
        public void UndoForTest() => UndoRename();
        public bool MessageFitsForTest => !message.AutoEllipsis && message.Height >= MessageHeight();
        public void SetScaleForTest(float newScale) => SetScale(newScale);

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

        JikanCandidate Selected => results.SelectedItem;

        void Style(Label l, Font f, Color c) { l.Font = f; l.ForeColor = c; l.BackColor = Theme.Bg; l.AutoEllipsis = true; }

        // the message wraps to as many lines as it needs, never cut off with "..."
        int MessageHeight(int width = -1) => Math.Max(S(40), TextRenderer.MeasureText(message.Text, message.Font, new Size(width < 0 ? message.Width : width, 0), TextFormatFlags.WordBreak).Height);

        void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            PopupMenu.CloseCurrent();
            var oldBody = fBody; var oldSmall = fSmall;
            fBody = Theme.Ui(9.5f, s); fSmall = Theme.Ui(8.75f, s);
            message.Font = fBody; search.Font = fBody; titleBox.Font = fBody;
            status.Font = fSmall; renameHead.Font = fSmall;
            results.SetScale(s);
            formatBox.SetScale(s);
            padBox.SetScale(s);
            preview.SetScale(s);
            Layout_();
            Invalidate();
            oldBody?.Dispose(); oldSmall?.Dispose();
        }

        // ---------------------------------------------------------------- layout: the rename part shows only in Rename mode
        void Layout_()
        {
            bool ren = mode == PickerMode.Rename;
            int w = S(ren ? 780 : 600), x = S(20), inner = w - 2 * S(20), y = S(16);
            message.SetBounds(x, y, inner, MessageHeight(inner)); y += message.Height + S(8);
            searchRect = new Rectangle(x, y, inner, S(34));
            PlaceInput(search, searchRect, S(34));
            SyncInputVisibility(search, true);
            y += searchRect.Height + S(10);
            results.SetBounds(x, y, inner, S(ren ? 156 : 216)); y += results.Height + S(6);
            status.SetBounds(x, y, inner, S(20)); y += S(26);
            foreach (var c in new Control[] { renameHead, formatBox, padBox, preview }) c.Visible = ren;
            if (ren)
            {
                renameHead.SetBounds(x, y, inner, S(18)); y += S(22);
                int dropGap = S(8), fmtW = S(192), padW = S(136);
                titleRect = new Rectangle(x, y, Math.Max(S(140), inner - fmtW - padW - dropGap * 2), S(34));
                PlaceInput(titleBox, titleRect, S(12));
                SyncInputVisibility(titleBox, true);
                formatBox.SetBounds(titleRect.Right + dropGap, y, fmtW, S(34));
                padBox.SetBounds(formatBox.Right + dropGap, y, padW, S(34)); y += S(44);
                preview.SetBounds(x, y, inner, S(236)); y += preview.Height + S(12);
            }
            else
            {
                titleRect = Rectangle.Empty;
                titleBox.Visible = false;
            }
            // the buttons wrap onto more rows when they don't fit one (the pop-up's four never do): size the row to them
            buttons.Width = inner;
            MakeButtons();
            int bh = Math.Max(S(42), buttons.GetPreferredSize(new Size(inner, 0)).Height);
            buttons.SetBounds(x, y, inner, bh); y += bh + S(10);
            ClientSize = new Size(w, y);
            Invalidate();
        }

        FlatBtn Btn(string text, bool primary, Action click)
        {
            var b = new FlatBtn(text, s, primary)
            {
                BackColor = Theme.Bg,
                Margin = new Padding(S(8), 0, 0, S(8)),
            };
            b.FitWidth(86, 28);
            b.Click += (o, e) => Log.Safe(click);
            b.Tag = click;
            return b;
        }

        FlatBtn primaryBtn, rememberBtn, undoBtn;

        void MakeButtons()
        {
            var old = buttons.Controls.Cast<Control>().ToList();
            buttons.Controls.Clear();
            foreach (var c in old) c.Dispose();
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
            if (cts.IsCancellationRequested || IsDisposed || Disposing) return;
            if (list == null) { status.Text = "Couldn't reach AniList. Check the connection and type again."; return; }
            var keep = Selected;
            found = list;
            if (keep != null && !found.Any(c => c.AniListId == keep.AniListId && c.MalId == keep.MalId)) found.Insert(0, keep);
            Fill();
            status.Text = found.Count == 0 ? "No anime found. Try another spelling or the Japanese title." : "Pick the right one. Seasons and parts are separate entries.";
            int i = keep == null ? -1 : found.FindIndex(c => c.AniListId == keep.AniListId && c.MalId == keep.MalId);
            if (i >= 0) results.SelectedIndex = i;
        }

        public void SetResultsForTest(List<JikanCandidate> list, int pick)
        {
            found = list ?? new List<JikanCandidate>();
            Fill();
            if (pick >= 0 && pick < found.Count) results.SelectedIndex = pick;
        }

        void Fill()
        {
            results.SetItems(found);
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
            preview.SetRows(rows);
            filling = false;
            if (rows.Count == 0 && Selected != null) status.Text = "No video files in this folder.";
            UpdateButtons();
        }

        void ApplyRename()
        {
            var todo = rows.Where(r => r.CanRename).ToList();
            if (todo.Count == 0 || Selected == null) return;
            if (BlendDialog.Show(this, "Rename " + todo.Count + " file" + (todo.Count > 1 ? "s" : "") + " in " + FolderName + "?\n\nEach file keeps its format and subtitles. Undo last rename puts the names back.",
                "Rename episodes", MessageBoxButtons.OKCancel, s) != DialogResult.OK) return;
            RenameFolder = folder;
            BeforeRename?.Invoke();
            try { EpisodeRename.Apply(rows, Moved, Paths.RenameUndo, PlayingPath?.Invoke()); }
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
        public void PressForTest(string text) { var b = buttons.Controls.OfType<FlatBtn>().First(x => x.Text == text); if (b.Enabled) ((Action)b.Tag)(); }
        public IEnumerable<string> ButtonTexts => buttons.Controls.OfType<FlatBtn>().Select(b => b.Text);
        // every button whose whole box shows inside the window (the pop-up once cut three of its four off)
        public IEnumerable<string> FullyShownButtonsForTest()
        {
            buttons.PerformLayout();
            return buttons.Controls.OfType<FlatBtn>().Where(b => b.Left >= 0 && b.Top >= 0 && b.Right <= buttons.Width && b.Bottom <= buttons.Height && buttons.Bottom <= ClientSize.Height).Select(b => b.Text);
        }
        public void SetFormatForTest(NameFormat f) => formatBox.SelectedIndex = Math.Max(0, Array.IndexOf(EpisodeRename.Formats, f));
        public string TitleText { get => titleBox.Text; set => titleBox.Text = value; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (searchRect.Contains(e.Location)) { search.Visible = true; search.Focus(); Invalidate(); }
            else if (mode == PickerMode.Rename && titleRect.Contains(e.Location)) { titleBox.Visible = true; titleBox.Focus(); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            DrawInputShell(g, searchRect, search.Focused, TextInputs.FocusAmount(search), search.Text.Length == 0 ? "Search AniList for an anime..." : null, true);
            if (mode == PickerMode.Rename && !titleRect.IsEmpty)
                DrawInputShell(g, titleRect, titleBox.Focused, TextInputs.FocusAmount(titleBox), titleBox.Text.Length == 0 ? "Anime title for episodes" : null, false);
        }

        void DrawInputShell(Graphics g, Rectangle r, bool focused, float focusT, string placeholder, bool searchIcon)
        {
            var sr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Surface.DrawRecessedField(g, r, S(8), s);
            Color border = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Theme.Stroke(g, sr, border, S(8), Math.Max(1, s));
            if (focusT > 0.01f) Theme.DrawFocusRing(g, sr, S(8), focusT, s);
            int textX = r.X + S(12);
            if (searchIcon)
            {
                float ix = r.X + S(12), iy = r.Y + r.Height / 2f - S(6);
                using (var pen = new Pen(Motion.Lerp(Theme.Sub, Theme.Accent, focusT), Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(pen, ix, iy, S(9.5f), S(9.5f));
                    g.DrawLine(pen, ix + S(8.2f), iy + S(8.2f), ix + S(12), iy + S(12));
                }
                textX = r.X + S(34);
            }
            if (placeholder != null && !focused)
                TextRenderer.DrawText(g, placeholder, fSmall, new Rectangle(textX, r.Y, Math.Max(0, r.Right - textX - S(12)), r.Height), Theme.Dim, Ux.L);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); debounce.Stop(); search.Visible = true; search.Focus(); search.SelectAll(); RunSearch(); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                Location = new Point(suggested.X, suggested.Y);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Finish(applied ? Choice : PickerChoice.None); return true; }
            if (keyData == Keys.Down && search.Focused && results.Count > 0) { results.Focus(); results.SelectedIndex = 0; return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { PopupMenu.CloseCurrent(); debounce.Dispose(); searchCts?.Cancel(); fBody?.Dispose(); fSmall?.Dispose(); }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- custom-drawn dark/OLED anime search list
        sealed class AnimeResultList : MbControl
        {
            readonly SmoothScroller sc;
            List<JikanCandidate> items = new List<JikanCandidate>();
            Font fMain, fSub;
            int selected = -1, hover = -1;

            public event EventHandler SelectedIndexChanged;
            public event EventHandler ItemActivated;

            int RowH => S(34);
            public int Count => items.Count;
            public JikanCandidate SelectedItem => selected >= 0 && selected < items.Count ? items[selected] : null;

            public int SelectedIndex
            {
                get => selected;
                set
                {
                    int next = value < 0 || value >= items.Count ? -1 : value;
                    if (selected == next) return;
                    selected = next;
                    EnsureVisible(selected);
                    Invalidate();
                    SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            public AnimeResultList(float scale) : base(scale)
            {
                BackColor = Theme.Bg;
                SetStyle(ControlStyles.Selectable, true);
                BuildFonts();
                sc = new SmoothScroller(this, () => Math.Max(0, items.Count * RowH + S(12) - Height)) { S = v => S(v) };
            }

            void BuildFonts()
            {
                var o1 = fMain; var o2 = fSub;
                fMain = Theme.Ui(9.5f, s);
                fSub = Theme.Ui(8.5f, s);
                Font = fMain;
                o1?.Dispose(); o2?.Dispose();
            }

            protected override void OnScaleChanged()
            {
                BuildFonts();
                sc.S = v => S(v);
                sc.Fit();
            }

            public void SetItems(List<JikanCandidate> list)
            {
                items = list ?? new List<JikanCandidate>();
                selected = -1;
                hover = -1;
                sc.JumpTo(0);
                sc.Fit();
                Invalidate();
            }

            void EnsureVisible(int idx)
            {
                if (idx < 0) return;
                int top = S(6) + idx * RowH, bot = top + RowH;
                if (top < sc.Value) sc.JumpTo(top - S(6));
                else if (bot > sc.Value + Height) sc.JumpTo(bot - Height + S(6));
            }

            int Hit(int y)
            {
                int i = (y + sc.Value - S(6)) / Math.Max(1, RowH);
                return i >= 0 && i < items.Count ? i : -1;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (e is HandledMouseEventArgs h) h.Handled = true;
                sc.Wheel(e.Delta, S(72));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                if (sc.MouseDown(e)) return;
                if (e.Button != MouseButtons.Left) return;
                int i = Hit(e.Y);
                if (i >= 0) SelectedIndex = i;
            }

            protected override void OnMouseDoubleClick(MouseEventArgs e)
            {
                base.OnMouseDoubleClick(e);
                if (e.Button != MouseButtons.Left) return;
                int i = Hit(e.Y);
                if (i >= 0) { SelectedIndex = i; ItemActivated?.Invoke(this, EventArgs.Empty); }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (sc.MouseMove(e)) return;
                int i = Hit(e.Y);
                if (i != hover) { hover = i; Invalidate(); }
            }

            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover >= 0) { hover = -1; Invalidate(); } }
            protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
            protected override void OnResize(EventArgs e) { base.OnResize(e); sc?.Fit(); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override bool IsInputKey(Keys keyData) =>
                keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Home || keyData == Keys.End || keyData == Keys.PageUp || keyData == Keys.PageDown || base.IsInputKey(keyData);

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (items.Count == 0) return;
                if (e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(items.Count - 1, selected + 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, selected <= 0 ? 0 : selected - 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
                else if (e.KeyCode == Keys.End) { SelectedIndex = items.Count - 1; e.Handled = true; }
                else if (e.KeyCode == Keys.Enter && selected >= 0) { ItemActivated?.Invoke(this, EventArgs.Empty); e.Handled = true; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                Surface.DrawElevatedCard(g, box, S(10), s);
                using (var clip = Theme.Round(new RectangleF(1, 1, Math.Max(1, Width - 2), Math.Max(1, Height - 2)), S(9)))
                {
                    var state = g.Save();
                    g.SetClip(clip);
                    int padX = S(8), barPad = S(12), rowW = Math.Max(0, Width - padX * 2 - barPad);
                    int rh = RowH;
                    int y0 = S(6) - sc.Value;
                    for (int i = 0; i < items.Count; i++)
                    {
                        int y = y0 + i * rh;
                        if (y + rh < 0 || y > Height) continue;
                        var rr = new Rectangle(padX, y + S(2), rowW, rh - S(4));
                        if (i == selected)
                        {
                            Theme.Fill(g, rr, Theme.AccentSoft, S(6));
                            Theme.Fill(g, new Rectangle(rr.X, rr.Y + S(6), Math.Max(2, S(3)), Math.Max(4, rr.Height - S(12))), Theme.Accent, S(1.5f));
                        }
                        else if (i == hover)
                        {
                            Theme.Fill(g, rr, Theme.CardHi, S(6));
                        }
                        var c = items[i];
                        int detailW = Math.Min(S(180), rowW * 35 / 100);
                        var nameR = new Rectangle(rr.X + S(12), rr.Y, Math.Max(0, rr.Width - detailW - S(18)), rr.Height);
                        var detR = new Rectangle(nameR.Right + S(6), rr.Y, Math.Max(0, detailW - S(6)), rr.Height);
                        MixedText.Draw(g, c.Name ?? "", fMain, nameR, Theme.Text);
                        if (!string.IsNullOrEmpty(c.Detail))
                            TextRenderer.DrawText(g, c.Detail, fSub, detR, Theme.Sub, Ux.R);
                    }
                    sc.DrawBar(g);
                    g.Restore(state);
                }
                Color edge = Focused ? Theme.Accent : Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f)), edge, S(10), Math.Max(1, s));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { sc?.Dispose(); fMain?.Dispose(); fSub?.Dispose(); fMain = fSub = null; }
                base.Dispose(disposing);
            }
        }

        // ---------------------------------------------------------------- custom-drawn dark/OLED rename preview table
        sealed class RenamePreviewList : MbControl
        {
            readonly SmoothScroller sc;
            List<RenameRow> items = new List<RenameRow>();
            Font fRow, fHead;
            int hover = -1, selected = -1;

            public event EventHandler RowToggled;

            int HeaderH => S(30);
            int RowH => S(30);

            public RenamePreviewList(float scale) : base(scale)
            {
                BackColor = Theme.Bg;
                SetStyle(ControlStyles.Selectable, true);
                BuildFonts();
                sc = new SmoothScroller(this, () => Math.Max(0, items.Count * RowH + S(6) - Math.Max(0, Height - HeaderH))) { S = v => S(v), TopInset = () => HeaderH + S(2) };
            }

            void BuildFonts()
            {
                var o1 = fRow; var o2 = fHead;
                fRow = Theme.Ui(8.75f, s);
                fHead = Theme.UiSemi(8.5f, s);
                Font = fRow;
                o1?.Dispose(); o2?.Dispose();
            }

            protected override void OnScaleChanged()
            {
                BuildFonts();
                sc.S = v => S(v);
                sc.Fit();
            }

            public void SetRows(List<RenameRow> list)
            {
                items = list ?? new List<RenameRow>();
                hover = -1;
                if (selected >= items.Count) selected = items.Count - 1;
                sc.Fit();
                Invalidate();
            }

            int Hit(int y)
            {
                if (y < HeaderH) return -1;
                int i = (y - HeaderH + sc.Value) / Math.Max(1, RowH);
                return i >= 0 && i < items.Count ? i : -1;
            }

            void ToggleRow(int i)
            {
                if (i < 0 || i >= items.Count) return;
                var r = items[i];
                if (r.Flag != RenameFlag.None) return;
                r.Include = !r.Include;
                Invalidate();
                RowToggled?.Invoke(this, EventArgs.Empty);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (e is HandledMouseEventArgs h) h.Handled = true;
                sc.Wheel(e.Delta, S(72));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                if (sc.MouseDown(e)) return;
                if (e.Button != MouseButtons.Left) return;
                int i = Hit(e.Y);
                if (i >= 0) { selected = i; ToggleRow(i); }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (sc.MouseMove(e)) return;
                int i = Hit(e.Y);
                if (i != hover) { hover = i; Invalidate(); }
            }

            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover >= 0) { hover = -1; Invalidate(); } }
            protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
            protected override void OnResize(EventArgs e) { base.OnResize(e); sc?.Fit(); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override bool IsInputKey(Keys keyData) =>
                keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Space || base.IsInputKey(keyData);

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (items.Count == 0) return;
                if (e.KeyCode == Keys.Down) { selected = Math.Min(items.Count - 1, selected + 1); Invalidate(); e.Handled = true; }
                else if (e.KeyCode == Keys.Up) { selected = Math.Max(0, selected <= 0 ? 0 : selected - 1); Invalidate(); e.Handled = true; }
                else if (e.KeyCode == Keys.Space && selected >= 0) { ToggleRow(selected); e.Handled = true; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                var box = new Rectangle(0, 0, Width - 1, Height - 1);
                Surface.DrawElevatedCard(g, box, S(10), s);

                int hh = HeaderH, rh = RowH;
                int barPad = S(12), usableW = Math.Max(0, Width - barPad);
                int chkArea = S(34);
                int colW = Math.Max(0, usableW - chkArea);
                int c0 = colW * 35 / 100, c1 = colW * 35 / 100, c2 = Math.Max(0, colW - c0 - c1);

                using (var clip = Theme.Round(new RectangleF(1, 1, Math.Max(1, Width - 2), Math.Max(1, Height - 2)), S(9)))
                {
                    var outer = g.Save();
                    g.SetClip(clip);

                    // header
                    using (var hb = new SolidBrush(Theme.CardSoft)) g.FillRectangle(hb, 0, 0, Width, hh);
                    using (var sep = new Pen(Theme.Border, 1)) g.DrawLine(sep, 0, hh, Width, hh);
                    TextRenderer.DrawText(g, "Now", fHead, new Rectangle(chkArea, 0, c0 - S(6), hh), Theme.Sub, Ux.L);
                    TextRenderer.DrawText(g, "New name", fHead, new Rectangle(chkArea + c0, 0, c1 - S(6), hh), Theme.Sub, Ux.L);
                    TextRenderer.DrawText(g, "Status", fHead, new Rectangle(chkArea + c0 + c1, 0, c2 - S(6), hh), Theme.Sub, Ux.L);

                    // rows clipped below header
                    var state = g.Save();
                    g.IntersectClip(new Rectangle(1, hh + 1, Math.Max(0, Width - 2), Math.Max(0, Height - hh - 2)));
                    int y0 = hh + S(3) - sc.Value;
                    for (int i = 0; i < items.Count; i++)
                    {
                        int y = y0 + i * rh;
                        if (y + rh < hh || y > Height) continue;
                        var r = items[i];
                        var rowR = new Rectangle(S(6), y + S(1), Math.Max(0, usableW - S(10)), rh - S(2));
                        if (i == hover && r.Flag == RenameFlag.None) Theme.Fill(g, rowR, Theme.CardHi, S(6));

                        // checkbox
                        int cbSize = S(15);
                        var cbR = new Rectangle(S(11), y + (rh - cbSize) / 2, cbSize, cbSize);
                        bool canTick = r.Flag == RenameFlag.None;
                        bool ticked = canTick && r.Include;
                        if (ticked)
                        {
                            Theme.Fill(g, cbR, Theme.Accent, S(4));
                            using (var pen = new Pen(Theme.Ink, Math.Max(1.6f, 1.6f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                                g.DrawLines(pen, new[]
                                {
                                    new PointF(cbR.X + cbSize * 0.22f, cbR.Y + cbSize * 0.52f),
                                    new PointF(cbR.X + cbSize * 0.43f, cbR.Y + cbSize * 0.74f),
                                    new PointF(cbR.X + cbSize * 0.78f, cbR.Y + cbSize * 0.28f),
                                });
                        }
                        else
                        {
                            Theme.Stroke(g, cbR, canTick ? Theme.Sub : Theme.Dim, S(4), Math.Max(1, s));
                        }

                        Color fg = r.Flag != RenameFlag.None || r.Result != null && !r.Done
                            ? (r.Flag == RenameFlag.Same ? Theme.Dim : Theme.Red)
                            : (r.Include ? Theme.Text : Theme.Dim);
                        MixedText.Draw(g, Path.GetFileName(r.OldPath) ?? "", fRow, new Rectangle(chkArea, y, c0 - S(6), rh), fg);
                        MixedText.Draw(g, r.NewPath != null ? Path.GetFileName(r.NewPath) : "", fRow, new Rectangle(chkArea + c0, y, c1 - S(6), rh), fg);
                        TextRenderer.DrawText(g, r.Status ?? "", fRow, new Rectangle(chkArea + c0 + c1, y, c2 - S(6), rh), fg, Ux.L);
                    }
                    g.Restore(state);

                    sc.DrawBar(g);
                    g.Restore(outer);
                }

                Color edge = Focused ? Theme.Accent : Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f)), edge, S(10), Math.Max(1, s));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { sc?.Dispose(); fRow?.Dispose(); fHead?.Dispose(); fRow = fHead = null; }
                base.Dispose(disposing);
            }
        }
    }
}
