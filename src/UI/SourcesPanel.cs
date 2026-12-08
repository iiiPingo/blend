using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    sealed class SourcePlay
    {
        public SourceDef Def;
        public SourceAnime Anime;
        public List<SourceEpisode> Episodes;
        public int Index;
    }

    // The Sources tab of the stream window. It is laid out like the My List tab: the search bar on top, the source pills under it
    // (each with a small x to delete the source, and a + pill at the end to add .json files), then the same poster grid.
    // A source with a browse address shows its default grid while the search box is empty.
    // Playing an episode hands off to the player (MainForm), which finds the video.
    sealed class SourcesPanel : MbControl
    {
        enum Screen { Search, Episodes }

        readonly Settings st;
        readonly Func<SourceClient> clientFor;
        readonly TextBox searchBox;
        readonly SmoothScroller sc;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        Font fHeading, fTitle, fBody, fBold, fSmall, fBadge;
        int titleLineH;
        List<SourceDef> sources = new List<SourceDef>();
        string selectedId, status = "", diagnostic = "", hover, pressed;
        Screen screen = Screen.Search;
        List<SourceAnime> results = new List<SourceAnime>();
        readonly Dictionary<string, List<SourceAnime>> browseCache = new Dictionary<string, List<SourceAnime>>();
        SourceAnime openAnime;
        List<SourceEpisode> episodes = new List<SourceEpisode>();
        Rectangle gridArea, searchRect, clearRect;
        StreamUi.Grid grid;
        int contentH;
        bool busy, loadedOnce, sample;
        int generation;                                                   // a newer search or browse makes an older answer stale
        CancellationTokenSource cts = new CancellationTokenSource();
        readonly Dictionary<string, Image> posters = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> posterAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public event Action<SourcePlay> Play;
        public Action<string> Notice { get; set; }                        // a toast: a source file that was skipped, and why
        public Func<string> ImportPathOverride { get; set; }              // tests: stands in for the file dialog (one file)
        public Func<string[]> ImportPathsOverride { get; set; }           // tests: the same, several files
        public Action<string> OpenFolderOverride { get; set; }
        public Func<string, Task<Image>> PosterFetch { get; set; }        // tests: no network
        public Func<IReadOnlyList<TrackerListEntry>> MyList { get; set; } // the loaded My List: a show on it shows its progress on the card

        public SourcesPanel(float scale, Settings settings, Func<SourceClient> client) : base(scale)
        {
            st = settings;
            clientFor = client;
            BackColor = Theme.Bg;
            BuildFonts();
            sc = new SmoothScroller(this, () => contentH - gridArea.Height) { S = v => S(v), TopInset = () => gridArea.Y };
            searchBox = TextInputs.Enhance(new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = fBody, Visible = false });
            searchBox.KeyDown += (o, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                _ = RunSearchAsync();
            };
            // like the other tabs: the box shows only while it has text or focus, so the search bar's placeholder can be drawn
            searchBox.GotFocus += (o, e) => { searchBox.Visible = true; Invalidate(); };
            searchBox.LostFocus += (o, e) => { if (searchBox.Text.Length == 0) searchBox.Visible = false; Invalidate(); };
            searchBox.TextChanged += (o, e) =>
            {
                if (searchBox.Text.Length > 0) searchBox.Visible = true;
                else if (loadedOnce) _ = ShowDefaultAsync();      // cleared: back to the source's default grid, if it has one
                Invalidate();
            };
            Controls.Add(searchBox);
        }

        void BuildFonts()
        {
            var a = fHeading; var b = fTitle; var c = fBody; var d = fBold; var e = fSmall; var f = fBadge;
            fHeading = Theme.UiSemi(12f, s); fTitle = Theme.UiSemi(9.75f, s); fBody = Theme.Ui(9.75f, s);
            fBold = Theme.UiSemi(9.25f, s); fSmall = Theme.Ui(8.5f, s); fBadge = Theme.UiSemi(8f, s);
            a?.Dispose(); b?.Dispose(); c?.Dispose(); d?.Dispose(); e?.Dispose(); f?.Dispose();
            titleLineH = StreamUi.TitleLineHeight(fTitle, s);
            if (searchBox != null) searchBox.Font = fBody;
        }
        protected override void OnScaleChanged() { BuildFonts(); Relayout(); }

        // ---------------------------------------------------------------- state
        public IReadOnlyList<SourceDef> Sources => sources;
        public string SelectedId => selectedId;
        public IReadOnlyList<SourceAnime> Results => results;
        public IReadOnlyList<SourceEpisode> Episodes => episodes;
        public string Status => status;
        public string Diagnostic => diagnostic;
        public bool OnEpisodes => screen == Screen.Episodes;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { Relayout(); return hits; } }
        public Rectangle SearchRect { get { Relayout(); return searchRect; } }
        public StreamUi.Grid GridForTest { get { Relayout(); return grid; } }

        SourceDef Selected => sources.FirstOrDefault(x => x.Id == selectedId);

        // the tab was opened: read the folder once
        public void Activate()
        {
            if (!loadedOnce) Reload();
            Relayout();
            FocusSearch();
        }

        // reads the folder again; select (an id just added) becomes the chosen source
        public void Reload(string select = null)
        {
            loadedOnce = true;
            var load = SourceStore.Load(Paths.Sources);
            foreach (var err in load.Errors) Notice?.Invoke("Skipped " + err);
            if (select != null && load.Sources.Any(x => x.Id == select)) selectedId = select;
            SetSources(load.Sources);
        }

        public void SetSources(IEnumerable<SourceDef> list)
        {
            loadedOnce = true;
            sources = list.ToList();
            browseCache.Clear();
            if (Selected == null) selectedId = sources.FirstOrDefault()?.Id;
            screen = Screen.Search;
            results = new List<SourceAnime>();
            status = ""; diagnostic = "";
            Relayout();
            Invalidate();
            if (!sample) _ = ShowDefaultAsync();
        }

        public void FocusSearch() { if (sources.Count > 0 && screen == Screen.Search && Selected != null) { searchBox.Visible = true; searchBox.Focus(); searchBox.SelectAll(); } }

        public bool HandleEscape()
        {
            if (screen != Screen.Episodes) return false;
            Back();
            return true;
        }

        void Back() { screen = Screen.Search; episodes = new List<SourceEpisode>(); openAnime = null; sc.JumpTo(0); Relayout(); Invalidate(); }

        // ---------------------------------------------------------------- doing things
        void SelectSource(string id)
        {
            if (selectedId == id) return;
            selectedId = id;
            results = new List<SourceAnime>();
            status = ""; diagnostic = "";
            sc.JumpTo(0);
            Relayout(); Invalidate();
            if (!string.IsNullOrWhiteSpace(searchBox.Text)) _ = RunSearchAsync(); else _ = ShowDefaultAsync();
        }

        Task RunSearchAsync() => SearchAsync(searchBox.Text);

        public async Task SearchAsync(string query)
        {
            var def = Selected;
            if (def == null || string.IsNullOrWhiteSpace(query)) return;
            int my = ++generation;
            busy = true;
            status = "Searching " + def.Name + "..."; diagnostic = "";
            Invalidate();
            try
            {
                var client = clientFor();
                var found = await client.SearchAsync(def, query, cts.Token);
                if (IsDisposed || my != generation || selectedId != def.Id) return;
                results = found;
                sc.JumpTo(0);
                status = found.Count == 0 ? "No results" : "";
                diagnostic = found.Count == 0 ? client.LastDiagnostic ?? "" : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed && my == generation) { results = new List<SourceAnime>(); status = ex is SourceException ? ex.Message : "Couldn't search " + def.Name + "."; diagnostic = ""; } }
            finally { if (my == generation) busy = false; if (!IsDisposed) { Relayout(); Invalidate(); } }
        }

        // the grid for an empty search box: the source's browse page, when it has one
        public async Task ShowDefaultAsync()
        {
            var def = Selected;
            if (def == null || !string.IsNullOrWhiteSpace(searchBox.Text)) return;
            if (def.Search.BrowseUrl == null) { results = new List<SourceAnime>(); status = ""; diagnostic = ""; Relayout(); Invalidate(); return; }
            if (browseCache.TryGetValue(def.Id, out var cached)) { results = cached; status = cached.Count == 0 ? "No results" : ""; sc.JumpTo(0); Relayout(); Invalidate(); return; }
            int my = ++generation;
            busy = true;
            status = "Loading " + def.Name + "..."; diagnostic = "";
            Invalidate();
            try
            {
                var client = clientFor();
                var found = await client.BrowseAsync(def, cts.Token);
                if (IsDisposed || my != generation || selectedId != def.Id || !string.IsNullOrWhiteSpace(searchBox.Text)) return;
                if (found.Count > 0) browseCache[def.Id] = found;
                results = found;
                sc.JumpTo(0);
                status = found.Count == 0 ? "No results" : "";
                diagnostic = found.Count == 0 ? client.LastDiagnostic ?? "" : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed && my == generation) { results = new List<SourceAnime>(); status = ex is SourceException ? ex.Message : "Couldn't load " + def.Name + "."; diagnostic = ""; } }
            finally { if (my == generation) busy = false; if (!IsDisposed) { Relayout(); Invalidate(); } }
        }

        public async Task OpenAnimeAsync(SourceAnime anime)
        {
            var def = Selected;
            if (def == null || busy || anime == null) return;
            busy = true;
            status = "Getting the episodes..."; diagnostic = "";
            Invalidate();
            try
            {
                var eps = await clientFor().EpisodesAsync(def, anime, cts.Token);
                if (IsDisposed || selectedId != def.Id) return;
                openAnime = anime;
                episodes = eps;
                screen = Screen.Episodes;
                sc.JumpTo(0);
                status = eps.Count == 0 ? "This show has no episodes listed." : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) status = ex is SourceException ? ex.Message : "Couldn't get the episodes."; }
            finally { busy = false; if (!IsDisposed) { Relayout(); Invalidate(); } }
        }

        void PlayEpisode(int index)
        {
            var def = Selected;
            if (def == null || openAnime == null || index < 0 || index >= episodes.Count) return;
            Play?.Invoke(new SourcePlay { Def = def, Anime = openAnime, Episodes = episodes.ToList(), Index = index });
        }

        void Import() => AddFiles(PickPaths());

        string[] PickPaths()
        {
            if (ImportPathsOverride != null) return ImportPathsOverride();
            if (ImportPathOverride != null) { string one = ImportPathOverride(); return string.IsNullOrEmpty(one) ? null : new[] { one }; }
            using (var d = new OpenFileDialog { Title = "Add sources", Filter = "Source files (*.json)|*.json", CheckFileExists = true, Multiselect = true })
                return d.ShowDialog(FindForm()) == DialogResult.OK ? d.FileNames : null;
        }

        // checks each file (id, name, search and the rest), copies the good ones into the sources folder, and selects the first one added
        public void AddFiles(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            string firstId = null;
            var errors = new List<string>();
            foreach (var p in paths)
            {
                string err = SourceStore.Import(Paths.Sources, p, out string id);
                if (err != null) errors.Add(Path.GetFileName(p) + ": " + err);
                else if (firstId == null) firstId = id;
            }
            if (firstId != null) { Reload(firstId); ResumeQuery(); }
            if (errors.Count > 0)
            {
                status = string.Join("; ", errors);
                Notice?.Invoke(status);
                Invalidate();
            }
        }

        // asks first, then removes the source's file and refreshes the pills
        public void DeleteSource(string id)
        {
            var d = sources.FirstOrDefault(x => x.Id == id);
            if (d == null) return;
            string text = "Delete \"" + d.Name + "\"?\nThis removes " + Path.GetFileName(d.File) + " from Blend's sources folder.";
            if (BlendDialog.ShowConfirm(FindForm(), text, "Delete source", "Delete", "Cancel", false, s) != DialogResult.OK) return;
            string error = SourceStore.Delete(Paths.Sources, d);
            Reload();
            ResumeQuery();
            if (error != null) { status = error; Notice?.Invoke(error); Invalidate(); }
        }

        // a typed search keeps its results across a change of sources
        void ResumeQuery()
        {
            if (!sample && Selected != null && !string.IsNullOrWhiteSpace(searchBox.Text)) _ = RunSearchAsync();
        }

        List<PopupItem> SourceMenu(string id) => new List<PopupItem>
        {
            new PopupItem { Text = "Delete source", Click = () => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => DeleteSource(id))); } },
        };

        void ShowSourceMenu(string id, Point at) =>
            new PopupMenu(s, SourceMenu(id), 4, S(150)).OpenAt(this, new Rectangle(at, new Size(1, 1)), "srcmenu");

        void OpenFolder()
        {
            Directory.CreateDirectory(Paths.Sources);
            if (OpenFolderOverride != null) { OpenFolderOverride(Paths.Sources); return; }
            Log.Safe(() => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Paths.Sources + "\"") { UseShellExecute = true }));
        }

        // ---------------------------------------------------------------- My List progress on a card
        // a show on the user's loaded My List: by MyAnimeList id, else by the same name
        public TrackerListEntry MatchMyList(SourceAnime a)
        {
            var list = MyList?.Invoke();
            if (list == null || list.Count == 0 || a == null) return null;
            if (a.MalId > 0)
            {
                var byId = list.FirstOrDefault(e => e.MalId == a.MalId);
                if (byId != null) return byId;
            }
            var names = new[] { a.Title, a.TitleEnglish }.Select(AniSkipService.NormTitle).Where(n => n.Length > 0).ToList();
            if (names.Count == 0) return null;
            return list.FirstOrDefault(e => new[] { e.TitleRomaji, e.TitleEnglish }.Select(AniSkipService.NormTitle).Any(n => n.Length > 0 && names.Contains(n)));
        }

        // ---------------------------------------------------------------- posters
        void AskPoster(SourceAnime a)
        {
            if (string.IsNullOrEmpty(a.Poster) || posters.ContainsKey(a.Poster) || !posterAsked.Add(a.Poster) || sample && PosterFetch == null) return;
            string url = a.Poster, referer = Selected?.BaseUrl;
            _ = Task.Run(async () =>
            {
                Image img = null;
                try { img = PosterFetch != null ? await PosterFetch(url) : await DownloadPosterAsync(url, referer); } catch { }
                if (img == null || IsDisposed || !IsHandleCreated) { img?.Dispose(); return; }
                try { BeginInvoke((Action)(() => { if (IsDisposed) { img.Dispose(); return; } posters[url] = img; Invalidate(); })); } catch { img.Dispose(); }
            });
        }

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        static async Task<Image> DownloadPosterAsync(string url, string referer)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (!string.IsNullOrEmpty(referer)) req.Headers.Referrer = new Uri(referer);
                req.Headers.UserAgent.ParseAdd(AniSkipService.UserAgent);
                using (var resp = await Http.SendAsync(req))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                    if (bytes.Length > 4 * 1024 * 1024) return null;
                    using (var ms = new MemoryStream(bytes))
                    using (var src = new Bitmap(ms))
                    {
                        var small = new Bitmap(180, 270);
                        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, 180, 270); }
                        return small;
                    }
                }
            }
        }

        // ---------------------------------------------------------------- layout (the same geometry as My List)
        Rectangle CardRect(int index) => new Rectangle(
            gridArea.X + index % Math.Max(1, grid.Cols) * (grid.CardW + grid.Gap),
            gridArea.Y + index / Math.Max(1, grid.Cols) * (grid.CardH + grid.Gap) - sc.Value,
            grid.CardW, grid.CardH);

        void Relayout()
        {
            hits.Clear();
            int pad = S(16), W = Width, fullW = Math.Max(S(240), W - pad * 2);
            searchRect = clearRect = gridArea = Rectangle.Empty;

            if (sources.Count == 0)
            {
                searchBox.Visible = false;
                int cw = Math.Min(S(420), W - pad * 2), cx = (W - cw) / 2, cy = Math.Max(pad, Height / 2 - S(110));
                hits["empty:card"] = new Rectangle(cx, cy, cw, S(200));
                hits["import"] = new Rectangle(cx + S(24), cy + S(112), cw - S(48), S(36));
                hits["folder"] = new Rectangle(cx + S(24), cy + S(154), cw - S(48), S(36));
                contentH = 0;
                return;
            }

            if (screen == Screen.Episodes)
            {
                searchBox.Visible = false;
                hits["back"] = new Rectangle(pad, 0, S(86), S(32));
                int top = S(32) + S(12);
                gridArea = new Rectangle(pad, top, fullW, Math.Max(S(100), Height - top - pad));
                contentH = episodes.Count * S(44) + S(8);
                hits["list"] = gridArea;
                for (int i = 0; i < episodes.Count; i++)
                {
                    var r = new Rectangle(pad, top + i * S(44) - sc.Value, fullW, S(40));
                    if (r.Bottom > top && r.Top < Height) hits["ep:" + i.ToString(CultureInfo.InvariantCulture)] = r;
                }
                return;
            }

            // search bar first, exactly where My List puts its own
            searchRect = new Rectangle(pad, 0, fullW, S(36));
            clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
            hits["search"] = searchRect;
            if (searchBox.Text.Length > 0) hits["clear"] = clearRect;
            int bh = searchBox.PreferredHeight;
            searchBox.SetBounds(searchRect.X + S(32), searchRect.Y + (searchRect.Height - bh) / 2, Math.Max(S(60), searchRect.Width - S(32) - S(34)), bh);
            searchBox.Visible = Selected != null && (searchBox.Focused || searchBox.Text.Length > 0);

            int filterY = searchRect.Bottom + S(10), filterH = S(28), xW = S(18);

            // one pill per source (its name and a small x), wrapping onto more rows like the status pills, then the + pill
            int sx = pad, sy = filterY, rowLimit = W - pad;
            foreach (var d in sources)
            {
                int pw = StreamUi.Measure(d.Name, fSmall) + S(14) + xW;
                if (sx + pw > rowLimit && sx > pad) { sx = pad; sy += filterH + S(6); }
                hits["del:" + d.Id] = new Rectangle(sx + pw - xW - S(4), sy + (filterH - xW) / 2, xW, xW);
                hits["src:" + d.Id] = new Rectangle(sx, sy, pw, filterH);
                sx += pw + S(6);
            }
            int aw = S(32);
            if (sx + aw > rowLimit && sx > pad) { sx = pad; sy += filterH + S(6); }
            hits["add"] = new Rectangle(sx, sy, aw, filterH);

            int listTop = sy + filterH + S(12);
            gridArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));
            hits["grid"] = gridArea;
            grid = StreamUi.MeasureGrid(gridArea.Width, s, titleLineH);
            int rows = (results.Count + grid.Cols - 1) / grid.Cols;
            contentH = rows > 0 ? rows * (grid.CardH + grid.Gap) - grid.Gap + S(8) : 0;
            for (int i = 0; i < results.Count; i++)
            {
                var r = CardRect(i);
                if (r.Bottom > gridArea.Top && r.Top < gridArea.Bottom) hits["card:" + i.ToString(CultureInfo.InvariantCulture)] = r;
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            foreach (var kv in hits)                                       // a pill's x sits on top of the pill
                if (kv.Key.StartsWith("del:") && kv.Value.Contains(p)) return kv.Key;
            foreach (var kv in hits)
            {
                if (kv.Key == "list" || kv.Key == "grid" || kv.Key == "search" || kv.Key == "empty:card" || !kv.Value.Contains(p)) continue;
                if ((kv.Key.StartsWith("ep:") || kv.Key.StartsWith("card:")) && !gridArea.Contains(p)) continue;
                return kv.Key;
            }
            return null;
        }

        bool ListActive => (screen == Screen.Episodes ? episodes.Count > 0 : results.Count > 0) && contentH > gridArea.Height;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (ListActive && sc.MouseMove(e)) { Cursor = Cursors.Default; return; }
            string h = HitAt(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = null; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!ListActive) return;
            sc.Wheel(e.Delta, S(72));
            Relayout();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (ListActive && sc.MouseDown(e)) return;
            pressed = HitAt(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (ListActive && sc.MouseUp(e)) return;
            if (e.Button == MouseButtons.Right)
            {
                string rk = HitAt(e.Location);
                if (rk != null && (rk.StartsWith("src:") || rk.StartsWith("del:"))) ShowSourceMenu(rk.Substring(4), e.Location);
                return;
            }
            string key = HitAt(e.Location), was = pressed;
            pressed = null;
            Invalidate();
            if (e.Button == MouseButtons.Left && key != null && key == was) Click_(key, e.Location);
            else if (e.Button == MouseButtons.Left && key == null && searchRect.Contains(e.Location) && Selected != null) { searchBox.Visible = true; searchBox.Focus(); }
        }

        void Click_(string key, Point p)
        {
            if (key == "import") Import();
            else if (key == "folder") OpenFolder();
            else if (key == "back") Back();
            else if (key == "clear") { searchBox.Text = ""; searchBox.Focus(); }
            else if (key == "add") Import();
            else if (key.StartsWith("del:")) DeleteSource(key.Substring(4));
            else if (key.StartsWith("src:")) SelectSource(key.Substring(4));
            else if (key.StartsWith("card:") && int.TryParse(key.Substring(5), out int ci) && ci >= 0 && ci < results.Count) _ = OpenAnimeAsync(results[ci]);
            else if (key.StartsWith("ep:") && int.TryParse(key.Substring(3), out int ei)) PlayEpisode(ei);
        }

        public void ClickForTest(Point p)
        {
            Relayout();
            string key = HitAt(p);
            if (key != null) Click_(key, p);
            else if (searchRect.Contains(p) && Selected != null) { searchBox.Visible = true; searchBox.Focus(); }
        }
        public void SetResultsForTest(IEnumerable<SourceAnime> found) { sample = true; results = found.ToList(); status = results.Count == 0 ? "No results" : ""; sc.JumpTo(0); Relayout(); Invalidate(); }
        public void SetEpisodesForTest(SourceAnime anime, IEnumerable<SourceEpisode> eps) { sample = true; openAnime = anime; episodes = eps.ToList(); screen = Screen.Episodes; sc.JumpTo(0); Relayout(); Invalidate(); }
        public void SetSearchTextForTest(string t) => searchBox.Text = t;
        public void SetDiagnosticForTest(string status, string diag) { this.status = status; diagnostic = diag; Invalidate(); }
        public void HoverForTest(string key) { hover = key; Invalidate(); }
        public IReadOnlyList<PopupItem> SourceMenuForTest(string id) => SourceMenu(id);

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Relayout();
            if (sources.Count == 0) { DrawEmpty(g); return; }
            if (screen == Screen.Episodes) { DrawEpisodes(g); return; }

            StreamUi.DrawSearchBar(g, s, searchRect, searchBox, Selected != null ? "Search " + Selected.Name + "..." : "Pick a source", fBody, clearRect, hover == "clear");

            foreach (var d in sources)
                if (hits.TryGetValue("src:" + d.Id, out var pr) && hits.TryGetValue("del:" + d.Id, out var xr))
                {
                    bool on = selectedId == d.Id, overX = hover == "del:" + d.Id;
                    StreamUi.DrawStatusPill(g, s, pr, "", on, hover == "src:" + d.Id || overX, fSmall);
                    TextRenderer.DrawText(g, d.Name, fSmall, new Rectangle(pr.X, pr.Y, xr.Left - pr.X, pr.Height), on ? Theme.Ink : Theme.Sub, Ux.C);
                    if (overX) Theme.Fill(g, xr, on ? Color.FromArgb(48, Theme.Ink) : Theme.CardHi, S(5));
                    TextRenderer.DrawText(g, "×", fSmall, xr, on ? Theme.Ink : Theme.Dim, Ux.C);
                }
            if (hits.TryGetValue("add", out var addR))
                StreamUi.DrawStatusPill(g, s, addR, "+", false, hover == "add", fBold);

            g.SetClip(gridArea);
            if (results.Count == 0)
            {
                string msg = status.Length > 0 ? status : Selected != null && Selected.Search.BrowseUrl == null ? "Search " + Selected.Name + " to see shows" : "";
                TextRenderer.DrawText(g, msg, fBody, new Rectangle(gridArea.X, gridArea.Y + gridArea.Height / 2 - S(22), gridArea.Width, S(24)), Theme.Dim, Ux.C);
                if (diagnostic.Length > 0)
                    TextRenderer.DrawText(g, diagnostic, fSmall, new Rectangle(gridArea.X + S(24), gridArea.Y + gridArea.Height / 2 + S(6), gridArea.Width - S(48), S(60)),
                        Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            else
            {
                for (int i = 0; i < results.Count; i++)
                {
                    var r = CardRect(i);
                    if (r.Bottom < gridArea.Y || r.Top > gridArea.Bottom) continue;
                    var a = results[i];
                    var mine = MatchMyList(a);
                    Image poster = null;
                    if (a.Poster != null) posters.TryGetValue(a.Poster, out poster);
                    if (poster == null) AskPoster(a);
                    float frac = mine != null && mine.TotalEpisodes > 0 && mine.WatchedEpisodes > 0 ? (float)mine.WatchedEpisodes / mine.TotalEpisodes : 0f;
                    string key = "card:" + i.ToString(CultureInfo.InvariantCulture);
                    StreamUi.DrawPosterCard(g, s, r, grid, titleLineH, a.Name(st.AnimeTitle), poster, mine?.ProgressLabel, frac, mine != null && mine.IsRewatching,
                        hover == key, pressed == key, fHeading, fTitle, fBadge);
                }
                if (contentH > gridArea.Height) sc.DrawBar(g);
            }
            g.ResetClip();
        }

        void DrawEpisodes(Graphics g)
        {
            if (hits.TryGetValue("back", out var back))
            {
                Color bg = pressed == "back" ? Theme.CardHover : hover == "back" ? Theme.CardHi : Theme.Card;
                Theme.Fill(g, back, bg, S(8));
                Theme.Stroke(g, new RectangleF(back.X + 0.5f, back.Y + 0.5f, back.Width - 1, back.Height - 1), Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, "< Back", fBold, back, Theme.Text, Ux.C);
                if (openAnime != null)
                    MixedText.Draw(g, openAnime.Name(st.AnimeTitle), fHeading, new Rectangle(back.Right + S(14), back.Y, Width - back.Right - S(30), back.Height), Theme.Text);
            }
            if (episodes.Count == 0) { TextRenderer.DrawText(g, status, fBody, new Rectangle(gridArea.X, gridArea.Y + S(24), gridArea.Width, S(24)), Theme.Dim, Ux.C); return; }
            g.SetClip(gridArea);
            foreach (var kv in hits)
            {
                if (!kv.Key.StartsWith("ep:")) continue;
                int i = int.Parse(kv.Key.Substring(3), CultureInfo.InvariantCulture);
                var r = kv.Value;
                Theme.Fill(g, r, hover == kv.Key ? Theme.CardHover : Theme.Card, S(8));
                TextRenderer.DrawText(g, episodes[i].Label, fBody, new Rectangle(r.X + S(14), r.Y, r.Width - S(60), r.Height), Theme.Text, Ux.L);
                TextRenderer.DrawText(g, Theme.GPlay, fBody, new Rectangle(r.Right - S(40), r.Y, S(30), r.Height), Theme.Accent, Ux.C);
            }
            if (contentH > gridArea.Height) sc.DrawBar(g);
            g.ResetClip();
        }

        void DrawEmpty(Graphics g)
        {
            if (!hits.TryGetValue("empty:card", out var card)) return;
            Surface.DrawElevatedCard(g, card, S(12), s);
            TextRenderer.DrawText(g, "No sources yet", fHeading, new Rectangle(card.X, card.Y + S(18), card.Width, S(26)), Theme.Text, Ux.C);
            TextRenderer.DrawText(g, "A source is a .json file that describes a site: where to search,\nhow its pages look, how to find the video.", fSmall,
                new Rectangle(card.X + S(16), card.Y + S(50), card.Width - S(32), S(44)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
            if (hits.TryGetValue("import", out var imp)) Button(g, imp, "Import .json source", true, hover == "import");
            if (hits.TryGetValue("folder", out var fol)) Button(g, fol, "Open sources folder", false, hover == "folder");
            if (status.Length > 0) TextRenderer.DrawText(g, status, fSmall, new Rectangle(card.X, card.Bottom + S(8), card.Width, S(40)), Theme.Red, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        void Button(Graphics g, Rectangle r, string text, bool primary, bool hot)
        {
            if (primary) Theme.FillAccent(g, r, S(8), topHighlight: true);
            else Surface.DrawElevatedCard(g, r, S(8), s, hot ? 1f : 0f);
            TextRenderer.DrawText(g, text, fBold, r, primary ? Theme.Ink : Theme.Text, Ux.C);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
                sc.Dispose();
                foreach (var img in posters.Values) img.Dispose();
                posters.Clear();
                fHeading?.Dispose(); fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fBadge?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
