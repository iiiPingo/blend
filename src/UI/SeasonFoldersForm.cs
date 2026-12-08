using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Settings > Anime > Make season folders: your Watching list (AniList or MAL), the shows still airing, one folder each.
    sealed class SeasonFoldersForm : Form
    {
        const int FormW = 540, FormH = 640;

        float s;
        readonly Settings st;
        readonly AniSkipService anime;
        readonly MalTracker mal;
        readonly PickerDropBtn siteBtn;
        readonly TextBox userBox, idBox;
        readonly Toggle mapToggle;
        readonly FlatBtn getBtn, browseBtn, closeBtn, createBtn;
        readonly ShowList list;
        Font fTitle, fSub, fLabel, fInput, fSmall;
        Rectangle cardRect, userRect, idRect, libRect;
        int userLabelY, idLabelY, libLabelY;
        string library = "";
        string status = "";
        bool busy;
        CancellationTokenSource cts = new CancellationTokenSource();

        public bool Changed { get; private set; }                   // a folder was made or mapped: the caller refreshes
        public Func<string> BrowseOverride { get; set; }            // tests: stands in for the folder dialog

        bool IsMal => siteBtn.SelectedIndex == 1;
        bool MalSignedIn => mal != null && mal.Connected;
        bool ShowUser => !(IsMal && MalSignedIn);                   // a signed-in MAL list is your own, no name needed
        bool ShowClientId => IsMal && !MalSignedIn;

        public SeasonFoldersForm(float scale, Settings settings, AniSkipService anime, MalTracker mal)
        {
            s = scale;
            st = settings;
            this.anime = anime;
            this.mal = mal;

            Text = "Season folders";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            BuildFonts();

            siteBtn = new PickerDropBtn(s, "seasonsite") { BackColor = Theme.Card };
            siteBtn.SetItems(new[] { "AniList", "MyAnimeList" });
            siteBtn.SelectedIndex = 0;
            siteBtn.SelectedIndexChanged += (o, e) => { LayoutControls(); Invalidate(); };

            userBox = MakeInput("");
            idBox = MakeInput(st.MalClientId ?? "");

            mapToggle = new Toggle("Tell Blend which anime each folder is", s) { BackColor = Theme.Card, On = true };
            getBtn = new FlatBtn("Get my list", s) { BackColor = Theme.Bg };
            getBtn.Click += (o, e) => _ = GetListAsync();
            browseBtn = new FlatBtn("Browse...", s) { BackColor = Theme.Card };
            browseBtn.Click += (o, e) => Browse();
            closeBtn = new FlatBtn("Close", s) { BackColor = Theme.Bg };
            closeBtn.Click += (o, e) => { DialogResult = Changed ? DialogResult.OK : DialogResult.Cancel; Close(); };
            createBtn = new FlatBtn("Create folders", s, true) { BackColor = Theme.Bg, Enabled = false };
            createBtn.Click += (o, e) => Create();
            list = new ShowList(s, () => st.AnimeTitle);
            list.TickChanged += () => { createBtn.Enabled = !busy && list.TickedCount > 0; Invalidate(); };

            library = !string.IsNullOrWhiteSpace(st.LastFolder) && System.IO.Directory.Exists(st.LastFolder)
                ? st.LastFolder
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Anime");

            Controls.AddRange(new Control[] { siteBtn, userBox, idBox, mapToggle, browseBtn, getBtn, list, closeBtn, createBtn });

            ClientSize = new Size(S(FormW), S(FormH));
            LayoutControls();
        }

        int S(float v) => (int)Math.Round(v * s);

        TextBox MakeInput(string text)
        {
            string val = text ?? "";
            var tb = TextInputs.Enhance(new TextBox
            {
                Text = val,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.CardSoft,
                ForeColor = Theme.Text,
                Font = fInput,
                Visible = val.Length > 0,
            });
            tb.GotFocus += (o, e) => { tb.Visible = true; Invalidate(); };
            tb.LostFocus += (o, e) => { if (tb.Text.Length == 0) tb.Visible = false; Invalidate(); };
            tb.TextChanged += (o, e) => { if (tb.Text.Length > 0 && !tb.Visible) tb.Visible = true; Invalidate(); };
            return tb;
        }

        void BuildFonts()
        {
            var o1 = fTitle; var o2 = fSub; var o3 = fLabel; var o4 = fInput; var o5 = fSmall;
            fTitle = Theme.UiSemi(13f, s);
            fSub = Theme.Ui(8.75f, s);
            fLabel = Theme.UiSemi(9.25f, s);
            fInput = Theme.Ui(9.5f, s);
            fSmall = Theme.Ui(8.5f, s);
            o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
            if (userBox != null) userBox.Font = fInput;
            if (idBox != null) idBox.Font = fInput;
        }

        void LayoutControls()
        {
            int pad = S(20), w = ClientSize.Width - pad * 2;
            int cx = pad + S(16), cw = w - S(32);
            int y = S(68) + S(14);

            // List: [site]
            siteBtn.Size = new Size(S(190), S(34));
            siteBtn.Location = new Point(cx, y + S(22));
            y += S(22) + S(34) + S(12);

            userBox.Visible = ShowUser && (userBox.Focused || userBox.Text.Length > 0);
            userLabelY = y;
            userRect = ShowUser ? new Rectangle(cx, y + S(22), cw, S(34)) : Rectangle.Empty;
            if (ShowUser) { PlaceInput(userBox, userRect); y += S(22) + S(34) + S(12); }

            idBox.Visible = ShowClientId && (idBox.Focused || idBox.Text.Length > 0);
            idLabelY = y;
            idRect = ShowClientId ? new Rectangle(cx, y + S(22), cw, S(34)) : Rectangle.Empty;
            if (ShowClientId) { PlaceInput(idBox, idRect); y += S(22) + S(34) + S(12); }

            libLabelY = y;
            browseBtn.Size = new Size(S(96), S(34));
            browseBtn.Location = new Point(cx + cw - browseBtn.Width, y + S(22));
            libRect = new Rectangle(cx, y + S(22), cw - browseBtn.Width - S(10), S(34));
            y += S(22) + S(34) + S(12);

            mapToggle.Location = new Point(cx, y);
            mapToggle.Size = new Size(cw, S(28));
            y += S(28) + S(14);

            cardRect = new Rectangle(pad, S(68), w, y - S(68));

            getBtn.Size = new Size(S(120), S(34));
            getBtn.Location = new Point(pad, cardRect.Bottom + S(14));

            int bottomY = ClientSize.Height - S(20) - S(34);
            createBtn.Size = new Size(S(130), S(34));
            createBtn.Location = new Point(ClientSize.Width - pad - createBtn.Width, bottomY);
            closeBtn.Size = new Size(S(88), S(34));
            closeBtn.Location = new Point(createBtn.Left - S(10) - closeBtn.Width, bottomY);

            int listTop = getBtn.Bottom + S(12);
            list.Bounds = new Rectangle(pad, listTop, w, Math.Max(S(80), bottomY - S(14) - listTop));
        }

        void PlaceInput(TextBox tb, Rectangle box)
        {
            int h = tb.PreferredHeight;
            tb.SetBounds(box.X + S(12), box.Y + (box.Height - h) / 2, Math.Max(S(40), box.Width - S(24)), h);
        }

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            foreach (var b in new MbControl[] { siteBtn, mapToggle, getBtn, browseBtn, closeBtn, createBtn, list }) b.SetScale(s);
            ClientSize = new Size(S(FormW), S(FormH));
            LayoutControls();
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Owner != null) SetScale(Dpi.ForWindow(Handle));
            Theme.ApplyTitleBar(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float ns = Dpi.FromMessage(m.WParam);
                var sug = Dpi.SuggestedRect(m.LParam);
                SetScale(ns);
                var target = SizeFromClientSize(new Size(S(FormW), S(FormH)));
                SetBounds(sug.X, sug.Y, target.Width, target.Height);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { DialogResult = Changed ? DialogResult.OK : DialogResult.Cancel; Close(); return true; }
            if (keyData == Keys.Enter && !busy && (userBox.Focused || idBox.Focused)) { _ = GetListAsync(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (ShowUser && userRect.Contains(e.Location)) { userBox.Visible = true; userBox.Focus(); Invalidate(); }
            else if (ShowClientId && idRect.Contains(e.Location)) { idBox.Visible = true; idBox.Focus(); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            int pad = S(20);
            TextRenderer.DrawText(g, "Season folders", fTitle, new Rectangle(pad, S(14), ClientSize.Width - pad * 2, S(24)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, "One folder for every airing anime on your Watching list", fSub, new Rectangle(pad, S(39), ClientSize.Width - pad * 2, S(18)), Theme.Dim, Ux.L);

            Surface.DrawElevatedCard(g, cardRect, S(10), s);
            Theme.Stroke(g, new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1, cardRect.Height - 1),
                Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));

            int cx = cardRect.X + S(16), cw = cardRect.Width - S(32);
            TextRenderer.DrawText(g, "List", fLabel, new Rectangle(cx, siteBtn.Top - S(22), cw, S(20)), Theme.Sub, Ux.L);
            if (ShowUser)
            {
                TextRenderer.DrawText(g, "User name", fLabel, new Rectangle(cx, userLabelY, cw, S(20)), Theme.Sub, Ux.L);
                DrawInputShell(g, userRect, userBox.Focused, TextInputs.FocusAmount(userBox), userBox.Text.Length == 0 ? "Your public list's user name" : null);
            }
            if (ShowClientId)
            {
                TextRenderer.DrawText(g, "MAL Client ID", fLabel, new Rectangle(cx, idLabelY, cw, S(20)), Theme.Sub, Ux.L);
                DrawInputShell(g, idRect, idBox.Focused, TextInputs.FocusAmount(idBox), idBox.Text.Length == 0 ? "Paste your Client ID (Settings > Connect MAL has a guide)" : null);
            }
            TextRenderer.DrawText(g, "Library folder", fLabel, new Rectangle(cx, libLabelY, cw, S(20)), Theme.Sub, Ux.L);
            DrawInputShell(g, libRect, false, 0f, null);
            TextRenderer.DrawText(g, library, fInput, new Rectangle(libRect.X + S(12), libRect.Y, libRect.Width - S(24), libRect.Height), Theme.Text, Ux.L);

            TextRenderer.DrawText(g, status, fSmall, new Rectangle(getBtn.Right + S(12), getBtn.Top, ClientSize.Width - getBtn.Right - S(12) - pad, getBtn.Height),
                Theme.Sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void DrawInputShell(Graphics g, Rectangle r, bool focused, float focusT, string placeholder)
        {
            var sr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Surface.DrawRecessedField(g, r, S(8), s);
            Color border = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Theme.Stroke(g, sr, border, S(8), Math.Max(1, s));
            if (focusT > 0.01f) Theme.DrawFocusRing(g, sr, S(8), focusT, s);
            if (placeholder != null && !focused)
                TextRenderer.DrawText(g, placeholder, fSmall, new Rectangle(r.X + S(12), r.Y, r.Width - S(24), r.Height), Theme.Dim, Ux.L);
        }

        // ---------------------------------------------------------------- doing things
        void SetStatus(string text) { status = text ?? ""; Invalidate(); }

        void SetBusy(bool on)
        {
            busy = on;
            if (IsDisposed || Disposing) return;
            Cursor = on ? Cursors.WaitCursor : Cursors.Default;
            getBtn.Enabled = !on;
            createBtn.Enabled = !on && list.TickedCount > 0;
        }

        void Browse()
        {
            string picked = BrowseOverride != null ? BrowseOverride() : FolderPicker.Pick(this, "Pick the library folder for your season folders", library);
            if (string.IsNullOrEmpty(picked)) return;
            library = picked;
            Invalidate();
        }

        public async Task GetListAsync()
        {
            if (busy || IsDisposed || Disposing) return;
            string user = userBox.Text.Trim();
            if (ShowUser && user.Length == 0) { SetStatus("Enter your user name first."); userBox.Visible = true; userBox.Focus(); return; }
            if (ShowClientId && idBox.Text.Trim().Length == 0) { SetStatus("Enter your MAL Client ID first."); idBox.Visible = true; idBox.Focus(); return; }
            SetBusy(true);
            SetStatus("Getting your list...");
            try
            {
                List<JikanCandidate> shows;
                if (IsMal)
                {
                    if (mal == null) { SetStatus("MyAnimeList isn't available here."); return; }
                    mal.ClientId = idBox.Text.Trim().Length > 0 ? idBox.Text.Trim() : mal.ClientId;
                    var stubs = await mal.WatchingAiringAsync(user, cts.Token);
                    shows = await SeasonFolders.WithAniListDetailsAsync(anime, stubs, cts.Token);
                    if (ShowClientId && idBox.Text.Trim().Length > 0 && st.MalClientId != idBox.Text.Trim()) { st.MalClientId = idBox.Text.Trim(); st.Save(); }
                }
                else
                {
                    shows = await anime.AiringWatchingAsync(user, cts.Token);
                    if (shows == null) { SetStatus("AniList didn't answer. Check the user name and that your list is public."); return; }
                }
                if (IsDisposed || Disposing) return;
                list.SetShows(shows);
                SetStatus(shows.Count == 0 ? "Nothing on your Watching list is airing right now."
                    : shows.Count + (shows.Count == 1 ? " show" : " shows") + " airing now. Untick any you don't want.");
            }
            catch (OperationCanceledException) { }
            catch (TrackerOffline) { SetStatus("Can't reach MyAnimeList. Check your connection."); }
            catch (Exception ex) { if (!IsDisposed && !Disposing) SetStatus(ex.Message); }
            finally { SetBusy(false); }
        }

        public void Create()
        {
            if (busy || IsDisposed || Disposing) return;
            var picked = list.Ticked();
            if (picked.Count == 0) return;
            if (string.IsNullOrWhiteSpace(library)) { SetStatus("Pick a library folder first."); return; }
            try
            {
                System.IO.Directory.CreateDirectory(library);
                var made = SeasonFolders.Create(library, picked, st.AnimeTitle, anime.Folders?.All());
                int mapped = mapToggle.On ? SeasonFolders.Map(anime, made) : 0;
                for (int i = 0; i < made.Count; i++) list.SetNote(made[i].Show, made[i].Existed ? "already there" : "made");
                int fresh = made.Count(m => !m.Existed);
                Changed = Changed || fresh > 0 || mapped > 0;
                st.LastFolder = library;
                st.Save();
                SetStatus((fresh == 0 ? "No new folders" : fresh + (fresh == 1 ? " folder made" : " folders made")) +
                    (made.Count - fresh > 0 ? ", " + (made.Count - fresh) + " already there" : "") +
                    (mapToggle.On ? ". Blend knows " + (mapped == 1 ? "this one" : "these") + " now." : "."));
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                SetStatus("Couldn't make the folders: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- tests
        public IReadOnlyList<JikanCandidate> ShowsForTest => list.All();
        public string StatusForTest => status;
        public string LibraryForTest { get => library; set { library = value; Invalidate(); } }
        public bool MapForTest { get => mapToggle.On; set => mapToggle.On = value; }
        public int SiteForTest { get => siteBtn.SelectedIndex; set => siteBtn.SelectedIndex = value; }
        public string UserForTest { get => userBox.Text; set => userBox.Text = value; }
        public string ClientIdForTest { get => idBox.Text; set => idBox.Text = value; }
        public bool UserShownForTest => ShowUser;
        public bool ClientIdShownForTest => ShowClientId;
        public void SetShowsForTest(IEnumerable<JikanCandidate> shows) { list.SetShows(shows); }
        public void TickForTest(int index, bool on) => list.SetTick(index, on);
        public string NoteForTest(int index) => list.NoteOf(index);
        public bool CreateEnabledForTest => createBtn.Enabled;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
                fTitle?.Dispose(); fSub?.Dispose(); fLabel?.Dispose(); fInput?.Dispose(); fSmall?.Dispose();
            }
            base.Dispose(disposing);
        }

        // the airing shows: a tick, the title in the chosen language, a detail line, and a note once folders are made
        sealed class ShowList : MbControl
        {
            sealed class Row { public JikanCandidate Show; public bool Tick = true; public string Note = ""; }
            readonly List<Row> rows = new List<Row>();
            readonly Func<string> lang;
            Font fRow, fSmallRow;
            int scroll, hover = -1;
            public event Action TickChanged;

            public ShowList(float scale, Func<string> lang) : base(scale)
            {
                this.lang = lang;
                BackColor = Theme.Bg;
                BuildFonts();
                Cursor = Cursors.Hand;
            }

            void BuildFonts()
            {
                var a = fRow; var b = fSmallRow;
                fRow = Theme.Ui(9.75f, s);
                fSmallRow = Theme.Ui(8.5f, s);
                a?.Dispose(); b?.Dispose();
            }
            protected override void OnScaleChanged() => BuildFonts();

            int RowH => S(40);
            int MaxScroll => Math.Max(0, rows.Count * RowH - Height + S(8));

            public int TickedCount => rows.Count(r => r.Tick);
            public List<JikanCandidate> Ticked() => rows.Where(r => r.Tick).Select(r => r.Show).ToList();
            public IReadOnlyList<JikanCandidate> All() => rows.Select(r => r.Show).ToList();
            public string NoteOf(int i) => i >= 0 && i < rows.Count ? rows[i].Note : null;

            public void SetShows(IEnumerable<JikanCandidate> shows)
            {
                rows.Clear();
                foreach (var sh in shows ?? new JikanCandidate[0]) rows.Add(new Row { Show = sh });
                scroll = 0;
                Invalidate();
                TickChanged?.Invoke();
            }

            public void SetTick(int i, bool on) { if (i >= 0 && i < rows.Count) { rows[i].Tick = on; Invalidate(); TickChanged?.Invoke(); } }
            public void SetNote(JikanCandidate show, string note) { var r = rows.FirstOrDefault(x => ReferenceEquals(x.Show, show)); if (r != null) { r.Note = note; Invalidate(); } }

            int RowAt(Point p) { int i = (p.Y + scroll - S(4)) / RowH; return p.Y >= S(4) && i >= 0 && i < rows.Count ? i : -1; }

            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = RowAt(e.Location); if (h != hover) { hover = h; Invalidate(); } }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); int i = RowAt(e.Location); if (i >= 0) SetTick(i, !rows[i].Tick); }
            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); scroll = Math.Max(0, Math.Min(MaxScroll, scroll - e.Delta * RowH / 120 * 2)); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                var box = new Rectangle(0, 0, Width, Height);
                Surface.DrawRecessedField(g, box, S(10), s);
                if (rows.Count == 0)
                {
                    TextRenderer.DrawText(g, "Your airing shows appear here", fRow, box, Theme.Dim, Ux.C);
                }
                else
                {
                    var state = g.Save();
                    g.SetClip(new Rectangle(S(2), S(2), Width - S(4), Height - S(4)));
                    for (int i = 0; i < rows.Count; i++)
                    {
                        int y = S(4) + i * RowH - scroll;
                        if (y + RowH < 0 || y > Height) continue;
                        var row = rows[i];
                        if (i == hover) Theme.Fill(g, new Rectangle(S(6), y, Width - S(12), RowH - S(2)), Color.FromArgb(150, Theme.CardSoft), S(7));
                        int cb = S(15);
                        var cbR = new Rectangle(S(14), y + (RowH - cb) / 2, cb, cb);
                        if (row.Tick)
                        {
                            Theme.Fill(g, cbR, Theme.Accent, S(4));
                            using (var pen = new Pen(Theme.Ink, Math.Max(1.6f, 1.6f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                                g.DrawLines(pen, new[]
                                {
                                    new PointF(cbR.X + cb * 0.22f, cbR.Y + cb * 0.52f),
                                    new PointF(cbR.X + cb * 0.43f, cbR.Y + cb * 0.74f),
                                    new PointF(cbR.X + cb * 0.78f, cbR.Y + cb * 0.28f),
                                });
                        }
                        else Theme.Stroke(g, cbR, Theme.Sub, S(4), Math.Max(1, s));
                        int tx = cbR.Right + S(12);
                        int noteW = row.Note.Length > 0 ? S(96) : 0;
                        MixedText.Draw(g, AniSkipService.DisplayTitle(row.Show, lang()), fRow, new Rectangle(tx, y + S(3), Width - tx - noteW - S(16), S(20)), row.Tick ? Theme.Text : Theme.Dim);
                        TextRenderer.DrawText(g, row.Show.Detail, fSmallRow, new Rectangle(tx, y + S(21), Width - tx - noteW - S(16), S(16)), Theme.Dim, Ux.L);
                        if (noteW > 0) TextRenderer.DrawText(g, row.Note, fSmallRow, new Rectangle(Width - noteW - S(14), y, noteW, RowH), Theme.Accent, Ux.R);
                    }
                    g.Restore(state);
                }
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f)),
                    Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { fRow?.Dispose(); fSmallRow?.Dispose(); fRow = fSmallRow = null; }
                base.Dispose(disposing);
            }
        }
    }
}
