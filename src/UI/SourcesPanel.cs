using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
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
        List<SourceEpisode> episodes = new List<SourceEpisode>();         // the show's episodes, oldest first: what the player gets
        // A long show is shown a page at a time, in the order picked (oldest or newest first): only the cards of the page on screen exist, and
        // only their pictures are asked for, so One Piece's 1,100+ episodes cost no more than a short show.
        const int EpPageSize = 60;
        List<SourceEpisode> epSorted = new List<SourceEpisode>(), epPage = new List<SourceEpisode>();
        int epPageIndex;
        int EpPages => Math.Max(1, (epSorted.Count + EpPageSize - 1) / EpPageSize);
        Rectangle gridArea, searchRect, clearRect;
        StreamUi.Grid grid;
        int contentH;
        int epCols = 3, epCardW, epCardH, epThumbH, epGap;                 // the episode cards: the same grid as the Downloads cards
        bool busy, loadedOnce, sample;
        int generation;                                                   // a newer search or browse makes an older answer stale
        CancellationTokenSource cts = new CancellationTokenSource();
        readonly Dictionary<string, Image> posters = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> posterOrder = new LinkedList<string>();    // pictures in the order they came, for the cap below
        const int MaxPictures = 200;                                            // about three pages of episodes, plus a grid of shows
        readonly HashSet<string> posterAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> posterFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // gave up for a passing reason: asked again when the user comes back to the source
        HashSet<string> toldErrors = new HashSet<string>();                                              // the "Skipped ..." toasts already shown for the folder as it is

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
        public IReadOnlyList<SourceEpisode> EpisodesShown => epPage;          // the page on screen, in the order picked
        public int EpisodePage => epPageIndex;
        public int EpisodePageCount => EpPages;
        public bool NewestFirst => st.SourcesNewestFirst;

        // Numeric order (a fraction like 12.5 stays between 12 and 13), the other way round for newest first; episodes with no number keep the
        // order they came in, after the numbered ones.
        void RebuildEpisodes(bool firstPage)
        {
            var keyed = episodes.Select((e, i) => new { e, i });
            var ordered = st.SourcesNewestFirst
                ? keyed.OrderBy(x => x.e.Value > 0 ? 0 : 1).ThenByDescending(x => x.e.Value).ThenBy(x => x.i)
                : keyed.OrderBy(x => x.e.Value > 0 ? 0 : 1).ThenBy(x => x.e.Value).ThenBy(x => x.i);
            epSorted = ordered.Select(x => x.e).ToList();
            if (firstPage) epPageIndex = 0;
            epPageIndex = Math.Max(0, Math.Min(EpPages - 1, epPageIndex));
            epPage = epSorted.Skip(epPageIndex * EpPageSize).Take(EpPageSize).ToList();
            sc.JumpTo(0);
        }

        void GoToPage(int page)
        {
            epPageIndex = Math.Max(0, Math.Min(EpPages - 1, page));
            RebuildEpisodes(false);
            Relayout(); Invalidate();
        }

        // "1 – 60" (the episode numbers on that page, in the order picked), or by position when they have none
        string RangeLabel(int page)
        {
            int a = page * EpPageSize, b = Math.Min(epSorted.Count, a + EpPageSize) - 1;
            if (a >= epSorted.Count) return "";
            string first = epSorted[a].NumberText.Length > 0 ? epSorted[a].NumberText : (a + 1).ToString(CultureInfo.InvariantCulture);
            string last = epSorted[b].NumberText.Length > 0 ? epSorted[b].NumberText : (b + 1).ToString(CultureInfo.InvariantCulture);
            return first == last ? first : first + " \u2013 " + last;
        }

        string SortLabel => st.SourcesNewestFirst ? "Sort: Newest first" : "Sort: Oldest first";

        void ToggleSort()
        {
            st.SourcesNewestFirst = !st.SourcesNewestFirst;
            try { st.Save(); } catch { }
            RebuildEpisodes(true);     // from the start of the newly ordered list
            Relayout(); Invalidate();
        }

        void ShowRangeMenu()
        {
            if (!hits.TryGetValue("pg:range", out var r) || PopupMenu.ShouldSwallowTrigger(this, "eprange")) return;
            var rows = new List<PopupItem>();
            for (int p = 0; p < EpPages; p++)
            {
                int page = p;
                rows.Add(new PopupItem { Text = RangeLabel(p), Selected = p == epPageIndex, Click = () => GoToPage(page) });
            }
            new PopupMenu(s, rows, 9, Math.Max(S(150), r.Width)).OpenAt(this, r, "eprange");
        }
        public string Status => status;
        public string Diagnostic => diagnostic;
        public bool OnEpisodes => screen == Screen.Episodes;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { Relayout(); return hits; } }
        public Rectangle SearchRect { get { Relayout(); return searchRect; } }
        public StreamUi.Grid GridForTest { get { Relayout(); return grid; } }

        SourceDef Selected => sources.FirstOrDefault(x => x.Id == selectedId);

        // ---------------------------------------------------------------- from My List
        bool holdDefault;                                                  // while loading the list for a search, the default grid is not fetched
        int linkMal;                                                       // the MAL id of the My List show being searched for, and the names it goes by
        HashSet<string> linkTitles;

        // the sources on disk (or as loaded), without loading anything else
        public List<SourceDef> ListSources() => loadedOnce ? sources.ToList() : SourceStore.Load(Paths.Sources).Sources;

        // Opens a source and searches it for a show of the user's list. The show's MAL id is kept: when the result with its name is
        // opened, the episodes carry it, so AniSkip and the lists know which anime is playing.
        public void SearchFor(string sourceId, string query, int malId, IEnumerable<string> titles)
        {
            if (!loadedOnce) { holdDefault = true; try { Reload(sourceId); } finally { holdDefault = false; } }
            if (!sources.Any(x => x.Id == sourceId) || string.IsNullOrWhiteSpace(query)) return;
            linkMal = malId;
            linkTitles = new HashSet<string>((titles ?? new string[0]).Select(AniSkipService.NormTitle).Where(n => n.Length > 0));
            Back();                                                        // out of a show's episodes, if one is open
            selectedId = sourceId;
            results = new List<SourceAnime>();
            status = ""; diagnostic = "";
            searchBox.Text = query;                                        // (a text change only fetches the default grid when it is empty)
            Relayout(); Invalidate();
            _ = RunSearchAsync();
        }

        // the same in the source already picked on the tab (the first one when the tab was never opened)
        public void SearchActive(string query, int malId, IEnumerable<string> titles)
        {
            if (!loadedOnce) { holdDefault = true; try { Reload(); } finally { holdDefault = false; } }
            SearchFor(selectedId, query, malId, titles);
        }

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
            foreach (var err in load.Errors) if (!toldErrors.Contains(err)) Notice?.Invoke("Skipped " + err);     // each + or x reloads: say it once
            toldErrors = new HashSet<string>(load.Errors);
            if (select != null && load.Sources.Any(x => x.Id == select)) selectedId = select;
            SetSources(load.Sources);
        }

        public void SetSources(IEnumerable<SourceDef> list)
        {
            loadedOnce = true;
            sources = list.ToList();
            browseCache.Clear();
            ForgetFailedPosters();
            if (Selected == null) selectedId = sources.FirstOrDefault()?.Id;
            screen = Screen.Search;
            results = new List<SourceAnime>();
            status = ""; diagnostic = "";
            Relayout();
            Invalidate();
            if (!sample && !holdDefault) _ = ShowDefaultAsync();
        }

        public void FocusSearch() { if (sources.Count > 0 && screen == Screen.Search && Selected != null) { searchBox.Visible = true; searchBox.Focus(); searchBox.SelectAll(); } }

        public bool HandleEscape()
        {
            if (screen != Screen.Episodes) return false;
            Back();
            return true;
        }

        void Back() { screen = Screen.Search; episodes = new List<SourceEpisode>(); epSorted = new List<SourceEpisode>(); epPage = new List<SourceEpisode>(); epPageIndex = 0; openAnime = null; sc.JumpTo(0); Relayout(); Invalidate(); }

        // ---------------------------------------------------------------- doing things
        // covers that gave up for a passing reason are asked again the next time they are on screen
        void ForgetFailedPosters()
        {
            if (posterFailed.Count == 0) return;
            foreach (var u in posterFailed) posterAsked.Remove(u);
            posterFailed.Clear();
            Invalidate();
        }

        void SelectSource(string id)
        {
            ForgetFailedPosters();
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
            int my = ++generation;                   // a search still on its way no longer belongs on screen
            busy = false;
            if (def.Search.BrowseUrl == null) { results = new List<SourceAnime>(); status = ""; diagnostic = ""; Relayout(); Invalidate(); return; }
            if (browseCache.TryGetValue(def.Id, out var cached)) { results = cached; status = cached.Count == 0 ? "No results" : ""; diagnostic = ""; sc.JumpTo(0); Relayout(); Invalidate(); return; }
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
            if (def == null || anime == null) return;
            if (busy) { status = "Still loading. Try again in a moment."; Invalidate(); return; }     // never a silent no
            busy = true;
            int my = generation;                     // a new search while these load means they are no longer wanted
            status = "Getting the episodes..."; diagnostic = "";
            Invalidate();
            try
            {
                var eps = await clientFor().EpisodesAsync(def, anime, cts.Token);
                if (IsDisposed || my != generation || selectedId != def.Id) return;
                // the show searched for from My List: its MAL id, unless the page named one
                if (anime.MalId <= 0 && linkMal > 0 && linkTitles != null &&
                    (linkTitles.Contains(AniSkipService.NormTitle(anime.Title)) || linkTitles.Contains(AniSkipService.NormTitle(anime.TitleEnglish)))) anime.MalId = linkMal;
                openAnime = anime;
                episodes = eps;
                RebuildEpisodes(true);
                screen = Screen.Episodes;
                sc.JumpTo(0);
                status = eps.Count == 0 ? "This show has no episodes listed." : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed && my == generation) status = ex is SourceException ? ex.Message : "Couldn't get the episodes."; }
            finally { if (my == generation) busy = false; if (!IsDisposed) { Relayout(); Invalidate(); } }
        }

        void PlayEpisode(int index)
        {
            var def = Selected;
            if (def == null || openAnime == null || index < 0 || index >= epPage.Count) return;
            int real = episodes.IndexOf(epPage[index]);      // the player's list is oldest first whatever the order on screen: "next" is the next episode
            if (real < 0) return;
            Play?.Invoke(new SourcePlay { Def = def, Anime = openAnime, Episodes = episodes.ToList(), Index = real });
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
        void AskPoster(SourceAnime a) => AskImage(a.Poster, false);

        // A show's poster (tall) or an episode's picture (wide, kept apart under "t|<address>"). Both are fetched the same way: the
        // source's address as the Referer and its own headers, so an image host that guards against hotlinking lets them through.
        void AskImage(string address, bool wide)
        {
            string key = wide ? "t|" + address : address;
            if (string.IsNullOrEmpty(address) || posters.ContainsKey(key) || !posterAsked.Add(key) || sample && PosterFetch == null) return;
            var def = Selected;
            string url = address, referer = def?.BaseUrl;
            var headers = def == null ? null : new Dictionary<string, string>(def.Headers, StringComparer.OrdinalIgnoreCase);   // the source's own headers (cookies, a User-Agent) go with its covers too
            _ = LoadImageAsync(key, url, referer, headers, wide);
        }

        // Starts on the UI thread (the browser's cookies are read there), downloads off it, and hands the picture back on it.
        async Task LoadImageAsync(string key, string url, string referer, Dictionary<string, string> headers, bool wide)
        {
            Image img = null;
            Action passing = () => { try { BeginInvoke((Action)(() => posterFailed.Add(key))); } catch { } };
            if (PosterFetch != null) { try { img = await PosterFetch(url); } catch { } }
            else
            {
                // An image host behind a bot check (Cloudflare) or a hotlink guard answers the browser that passed it, not a bare request:
                // the cookies and User-Agent of Blend's own browser profile for that host go with the request, under the source's own headers.
                var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var fromBrowser = await clientFor().BrowserHeadersAsync(url, cts.Token);
                    if (fromBrowser != null) foreach (var kv in fromBrowser) asked[kv.Key] = kv.Value;
                }
                catch { }
                if (headers != null) foreach (var kv in headers) asked[kv.Key] = kv.Value;
                img = await Task.Run(() => FetchPosterWithRetryAsync(url, referer, passing, asked, wide));
            }
            if (img == null || IsDisposed || !IsHandleCreated) { img?.Dispose(); return; }
            posters[key] = img;
            posterOrder.AddLast(key);
            // a long show paged through must not keep every picture: the oldest ones go (and are asked for again if they come back on screen)
            while (posterOrder.Count > MaxPictures)
            {
                string old = posterOrder.First.Value;
                posterOrder.RemoveFirst();
                if (posters.TryGetValue(old, out var gone)) { posters.Remove(old); gone.Dispose(); }
                posterAsked.Remove(old);
            }
            Invalidate();
        }

        // A picture that can be drawn: one that was disposed under us (Width throws) is forgotten and asked for again, never drawn.
        Image Picture(string key)
        {
            if (!posters.TryGetValue(key, out var img)) return null;
            try { if (img.Width > 0 && img.Height > 0) return img; }
            catch (ArgumentException) { }
            posters.Remove(key);
            posterAsked.Remove(key);
            return null;
        }

        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) };   // no cookie jar: a source's own Cookie header is sent as listed

        // .NET allows 2 connections per host unless told otherwise, which starves a screenful of covers; the gate below queues
        // them here instead, so the wait is not counted against a download's own 15 s
        static readonly SemaphoreSlim PosterGate = new SemaphoreSlim(6);
        const int PosterTries = 3;

        static SourcesPanel()
        {
            try { if (ServicePointManager.DefaultConnectionLimit < 12) ServicePointManager.DefaultConnectionLimit = 12; } catch { }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        // a cover that fails for a passing reason (timeout, a dropped connection, 429/5xx) is tried again; one that is refused or
        // can't be read (403/404, a format GDI+ doesn't decode such as WebP) is not. Why it failed goes to the log (host only).
        // onPassingFailure runs when it gave up on a reason that may clear up (not for a refusal or an unreadable format)
        internal static async Task<Image> FetchPosterWithRetryAsync(string url, string referer, Action onPassingFailure = null, IDictionary<string, string> headers = null, bool wide = false)
        {
            string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";
            for (int attempt = 1; attempt <= PosterTries; attempt++)
            {
                bool again;
                string why;
                await PosterGate.WaitAsync();
                try { return await DownloadPosterAsync(url, referer, headers, wide); }
                catch (PosterException ex) { why = ex.Message; again = ex.Transient; }
                catch (TaskCanceledException) { why = "timed out"; again = true; }
                catch (HttpRequestException ex) { why = "request failed: " + (ex.InnerException?.Message ?? ex.Message); again = true; }
                catch (IOException ex) { why = "connection dropped: " + ex.Message; again = true; }
                catch (Exception ex) { why = "can't be read as a picture (" + ex.Message + ")"; again = false; }
                finally { PosterGate.Release(); }
                if (!again || attempt == PosterTries)
                {
                    Log.Note("Sources: a cover from " + host + " did not load: " + why + (again ? " (gave up after " + PosterTries + " tries)" : ""));
                    if (again) onPassingFailure?.Invoke();
                    return null;
                }
                await Task.Delay(attempt * 1000);
            }
            return null;
        }

        sealed class PosterException : Exception
        {
            public readonly bool Transient;
            public PosterException(string m, bool transient) : base(m) { Transient = transient; }
        }

        // a browser's own User-Agent: an image host that guards against hotlinking turns away anything that doesn't look like one
        internal const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
        static readonly HashSet<string> NotForPictures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Host", "Content-Length", "Content-Type", "Connection", "Transfer-Encoding", "Accept-Encoding", "Range", "Expect" };

        // The picture is asked for the way the site's own page would: its address as the Referer, a browser's User-Agent, and then the
        // source's listed headers on top (they win, so a source can name its own User-Agent or Referer, or add a cookie).
        internal static void AddPosterHeaders(HttpRequestMessage req, string referer, IDictionary<string, string> headers)
        {
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            if (Uri.TryCreate(referer, UriKind.Absolute, out var r)) req.Headers.Referrer = r;
            if (headers == null) return;
            foreach (var kv in headers)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value) || NotForPictures.Contains(kv.Key)) continue;
                try { req.Headers.Remove(kv.Key); req.Headers.TryAddWithoutValidation(kv.Key, kv.Value); } catch { }
            }
        }

        static async Task<Image> DownloadPosterAsync(string url, string referer, IDictionary<string, string> headers, bool wide)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                AddPosterHeaders(req, referer, headers);
                using (var resp = await Http.SendAsync(req))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        int code = (int)resp.StatusCode;
                        throw new PosterException("HTTP " + code.ToString(CultureInfo.InvariantCulture), code == 429 || code >= 500);
                    }
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                    if (bytes.Length == 0) throw new PosterException("empty answer", true);     // a cut-off download, not a picture: asked again, never shown as a black box
                    if (bytes.Length > 4 * 1024 * 1024) throw new PosterException("picture is over 4 MB", false);
                    using (var ms = new MemoryStream(bytes))
                    using (var src = new Bitmap(ms))
                    {
                        var small = wide ? new Bitmap(320, 180) : new Bitmap(180, 270);
                        using (var g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            if (!wide) g.DrawImage(src, 0, 0, 180, 270);
                            else
                            {
                                // an episode picture fills the 16:9 tile: the middle of it, cropped, never stretched
                                float want = 16f / 9f, have = src.Width / (float)Math.Max(1, src.Height);
                                var from = have > want ? new RectangleF((src.Width - src.Height * want) / 2f, 0, src.Height * want, src.Height)
                                                       : new RectangleF(0, (src.Height - src.Width / want) / 2f, src.Width, src.Width / want);
                                g.DrawImage(src, new Rectangle(0, 0, 320, 180), from, GraphicsUnit.Pixel);
                            }
                        }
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

        Rectangle EpisodeRect(int index) => new Rectangle(
            gridArea.X + index % Math.Max(1, epCols) * (epCardW + epGap),
            gridArea.Y + index / Math.Max(1, epCols) * (epCardH + epGap) - sc.Value,
            epCardW, epCardH);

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
                int sortW = StreamUi.Measure(SortLabel, fBold) + S(28);
                hits["sort"] = new Rectangle(pad + fullW - sortW, 0, sortW, S(32));
                int top = S(32) + S(12);
                if (EpPages > 1)
                {
                    // Prev, the range (a list of all of them), Next
                    int py = S(32) + S(10), ph = S(30);
                    hits["pg:prev"] = new Rectangle(pad, py, S(76), ph);
                    hits["pg:range"] = new Rectangle(pad + S(76) + S(8), py, S(170), ph);
                    hits["pg:next"] = new Rectangle(hits["pg:range"].Right + S(8), py, S(76), ph);
                    top = py + ph + S(12);
                }
                gridArea = new Rectangle(pad, top, fullW, Math.Max(S(100), Height - top - pad));
                hits["list"] = gridArea;
                // the Downloads grid's own sums: 2 to 4 columns of about 210, a 16:9 picture, a title line and a subtitle line
                epGap = S(12);
                epCols = Math.Max(2, Math.Min(4, (fullW + epGap) / Math.Max(1, S(210) + epGap)));
                epCardW = Math.Max(S(140), (fullW - (epCols - 1) * epGap) / epCols);
                epThumbH = (int)Math.Round(Math.Max(S(60), epCardW - S(12)) * 9f / 16f);
                epCardH = S(6) + epThumbH + S(8) + titleLineH + S(3) + S(16) + S(8);
                int epRows = (epPage.Count + epCols - 1) / epCols;
                contentH = epRows > 0 ? epRows * (epCardH + epGap) - epGap + S(8) : 0;
                for (int i = 0; i < epPage.Count; i++)
                {
                    var r = EpisodeRect(i);
                    if (r.Bottom > gridArea.Top && r.Top < gridArea.Bottom) hits["ep:" + i.ToString(CultureInfo.InvariantCulture)] = r;
                }
                return;
            }

            // search bar first, exactly where My List puts its own
            searchRect = new Rectangle(pad, 0, fullW, S(36));
            clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
            hits["search"] = searchRect;
            if (searchBox.Text.Length > 0) hits["clear"] = clearRect;
            StreamUi.PlaceInput(searchBox, searchRect, S(32), S(34), s);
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

        bool ListActive => (screen == Screen.Episodes ? epPage.Count > 0 : results.Count > 0) && contentH > gridArea.Height;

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
            else if (key == "sort") ToggleSort();
            else if (key == "pg:prev") { if (epPageIndex > 0) GoToPage(epPageIndex - 1); }
            else if (key == "pg:next") { if (epPageIndex < EpPages - 1) GoToPage(epPageIndex + 1); }
            else if (key == "pg:range") ShowRangeMenu();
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
        public void SetEpisodesForTest(SourceAnime anime, IEnumerable<SourceEpisode> eps) { sample = true; openAnime = anime; episodes = eps.ToList(); RebuildEpisodes(true); screen = Screen.Episodes; sc.JumpTo(0); Relayout(); Invalidate(); }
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
                    DrawGlyph(g, xr, false, on ? Theme.Ink : overX ? Theme.Text : Theme.Sub);
                }
            if (hits.TryGetValue("add", out var addR))
            {
                StreamUi.DrawStatusPill(g, s, addR, "", false, hover == "add", fSmall);
                DrawGlyph(g, addR, true, hover == "add" ? Theme.Text : Theme.Sub);
            }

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
                    Image poster = a.Poster != null ? Picture(a.Poster) : null;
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

        // the x and + on the pills, drawn as lines so they stay crisp (a font's tiny x and + were hard to read)
        void DrawGlyph(Graphics g, Rectangle r, bool plus, Color c)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, rad = S(plus ? 5f : 3.6f);
            using (var pen = new Pen(c, Math.Max(1.5f, 1.6f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (plus) { g.DrawLine(pen, cx - rad, cy, cx + rad, cy); g.DrawLine(pen, cx, cy - rad, cx, cy + rad); }
                else { g.DrawLine(pen, cx - rad, cy - rad, cx + rad, cy + rad); g.DrawLine(pen, cx + rad, cy - rad, cx - rad, cy + rad); }
            }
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
                    MixedText.Draw(g, openAnime.Name(st.AnimeTitle), fHeading, new Rectangle(back.Right + S(14), back.Y, Math.Max(S(40), (hits.TryGetValue("sort", out var sr0) ? sr0.Left : Width - S(16)) - back.Right - S(26)), back.Height), Theme.Text);
            }
            if (hits.TryGetValue("sort", out var sortR)) DrawPill(g, sortR, SortLabel, true, "sort");
            if (hits.TryGetValue("pg:prev", out var prevR))
            {
                DrawPill(g, prevR, "\u2039 Prev", epPageIndex > 0, "pg:prev");
                var rangeR = hits["pg:range"];
                DrawPill(g, rangeR, RangeLabel(epPageIndex) + "  \u25BE", true, "pg:range");
                DrawPill(g, hits["pg:next"], "Next \u203A", epPageIndex < EpPages - 1, "pg:next");
                var info = new Rectangle(hits["pg:next"].Right + S(12), prevR.Y, Math.Max(S(40), Width - hits["pg:next"].Right - S(28)), prevR.Height);
                TextRenderer.DrawText(g, episodes.Count.ToString(CultureInfo.InvariantCulture) + " episodes, page " + (epPageIndex + 1).ToString(CultureInfo.InvariantCulture) + " of " + EpPages.ToString(CultureInfo.InvariantCulture), fSmall, info, Theme.Dim, Ux.L);
            }
            if (episodes.Count == 0) { TextRenderer.DrawText(g, status, fBody, new Rectangle(gridArea.X, gridArea.Y + S(24), gridArea.Width, S(24)), Theme.Dim, Ux.C); return; }
            g.SetClip(gridArea);
            foreach (var kv in hits.ToList())
            {
                if (!kv.Key.StartsWith("ep:")) continue;
                int i = int.Parse(kv.Key.Substring(3), CultureInfo.InvariantCulture);
                if (i < epPage.Count) DrawEpisodeCard(g, epPage[i], kv.Value, hover == kv.Key, pressed == kv.Key);
            }
            if (contentH > gridArea.Height) sc.DrawBar(g);
            g.ResetClip();
        }

        // a dark rounded pill like the Back button: the sort button and the page buttons
        void DrawPill(Graphics g, Rectangle r, string text, bool enabled, string key)
        {
            Color bg = enabled && pressed == key ? Theme.CardHover : enabled && hover == key ? Theme.CardHi : Theme.Card;
            Theme.Fill(g, r, bg, S(8));
            Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
            TextRenderer.DrawText(g, text, fBold, r, enabled ? Theme.Text : Theme.Dim, Ux.C);
        }

        // an episode as the Downloads grid draws a video: a rounded card, a 16:9 picture with a play button over it (the button alone
        // when there is no picture or it hasn't loaded), the title in bold under it and a muted line under that
        void DrawEpisodeCard(Graphics g, SourceEpisode ep, Rectangle r, bool hot, bool down)
        {
            int lift = hot && !down ? S(2) : 0;
            var dr = new Rectangle(r.X, r.Y - lift, r.Width, r.Height);
            Surface.DrawElevatedCard(g, dr, S(10), s, hot ? 1f : 0f, down ? 1f : 0f);
            var thumbR = new Rectangle(dr.X + S(6), dr.Y + S(6), Math.Max(S(20), dr.Width - S(12)), epThumbH);

            Image pic = string.IsNullOrEmpty(ep.Thumbnail) ? null : Picture("t|" + ep.Thumbnail);
            if (pic == null && !string.IsNullOrEmpty(ep.Thumbnail)) AskImage(ep.Thumbnail, true);
            var st0 = g.Save();
            using (var clip = Theme.Round(thumbR, S(7)))
            {
                g.SetClip(clip, CombineMode.Intersect);
                if (pic != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(pic, thumbR);
                    if (hot) g.FillRectangle(Theme.Brush(Theme.PosterHoverShade), thumbR);
                }
                else Theme.FillGradient(g, thumbR, Theme.CardSoft, Theme.FieldTop, S(7));
            }
            g.Restore(st0);
            Theme.Stroke(g, new RectangleF(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1, thumbR.Height - 1),
                hot ? Theme.BorderHover : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(7), Math.Max(1, s));

            if (pic == null || hot)
            {
                int playSz = S(32);
                var playR = new Rectangle(thumbR.X + (thumbR.Width - playSz) / 2, thumbR.Y + (thumbR.Height - playSz) / 2, playSz, playSz);
                Theme.Fill(g, playR, hot ? Theme.Accent : Theme.PosterPlay, playSz / 2f);
                using (var fIcon = Theme.Icons(10f, s))
                    Theme.Glyph(g, Theme.GPlay, fIcon, playR, hot ? Theme.Ink : Theme.Text);
            }

            bool numbered = ep.NumberText.Length > 0;
            string title = numbered ? "Episode " + ep.NumberText : (string.IsNullOrEmpty(ep.Title) ? "Episode" : ep.Title);
            string sub = numbered ? ep.Title ?? "" : openAnime?.Name(st.AnimeTitle) ?? "";
            var titleR = new Rectangle(dr.X + S(8), thumbR.Bottom + S(6), Math.Max(S(20), dr.Width - S(16)), titleLineH);
            MixedText.Draw(g, title, fTitle, titleR, Theme.Text);
            var subR = new Rectangle(dr.X + S(8), titleR.Bottom + S(2), Math.Max(S(20), dr.Width - S(16)), S(16));
            TextRenderer.DrawText(g, sub, fSmall, subR, Theme.Dim, Ux.L);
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
