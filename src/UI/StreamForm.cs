using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    enum StreamTab { Nyaa, MoviesSeries, Magnet }
    enum MediaFilter { All, Movies, Series }
    enum MediaScreen { Search, SeriesDetail, Streams }

    // Minimal Dark/OLED stream picker: RSS search, Movies & Series (Stremio addons + Cinemeta), and Magnet / File.
    sealed class StreamForm : Form
    {
        public const int DefaultWidth = 780, DefaultHeight = 580;
        public const int MinWidth = 640, MinHeight = 460;
        static readonly Color SeedGreen = Color.FromArgb(95, 208, 104);
        static readonly Color HdrGold = Color.FromArgb(242, 193, 78);
        static readonly Color ErrorCoral = Color.FromArgb(242, 95, 92);

        float s;
        readonly Settings st;
        readonly NyaaClient client = new NyaaClient();
        readonly StremioClient stremio = new StremioClient();
        readonly View view;

        public event Action<string> StreamSelected;
        public event Action<StreamPick> StreamPickSelected;
        public NyaaClient ClientForTest => client;
        public StremioClient StremioClientForTest => stremio;
        public float ScaleForTest => s;

        readonly StreamHistory history;
        public StreamHistory HistoryForTest => history;

        public StreamForm(float scale, Settings settings, StreamHistory streamHistory = null)
        {
            s = scale;
            st = settings;
            NyaaClient.ExtraTrackers = st.StreamTrackers;
            history = streamHistory ?? new StreamHistory(Paths.StreamHistory);
            Text = "Open stream";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            MinimumSize = new Size(S(MinWidth), S(MinHeight));
            KeyPreview = true;

            var r = st.StreamWindow;
            if (!r.IsEmpty && r.Width >= MinimumSize.Width && r.Height >= MinimumSize.Height &&
                Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
            }
            else
            {
                StartPosition = FormStartPosition.CenterParent;
                ClientSize = new Size(S(DefaultWidth), S(DefaultHeight));
            }

            view = new View(this) { Dock = DockStyle.Fill };
            Controls.Add(view);
        }

        int S(float v) => (int)Math.Round(v * s);

        public void SetSampleItemsForTest(IList<NyaaItem> items, string query = "Frieren") => view.SetSampleItems(items, query);
        public void SetTabForTest(bool magnetTab) => view.SetTab(magnetTab ? StreamTab.Magnet : StreamTab.Nyaa);
        public void SetTabForTest(StreamTab tab) => view.SetTab(tab);
        public void SetGroupForTest(string group) => view.SetGroupForTest(group);
        public void SetSortForTest(NyaaSort sort) => view.SetSortForTest(sort);
        public void SetMediaSearchSampleForTest(IList<StremioCatalogItem> items, string query = "Inception", MediaFilter filter = MediaFilter.All) =>
            view.SetMediaSearchSample(items, query, filter);
        public void SetSeriesDetailSampleForTest(StremioCatalogItem show, StremioSeriesMeta meta, int seasonIdx = 0) =>
            view.SetSeriesDetailSample(show, meta, seasonIdx);
        public void SetStreamsSampleForTest(StremioCatalogItem item, StremioEpisode ep, IList<StremioStream> streams) =>
            view.SetStreamsSample(item, ep, streams);
        public void HoverDownloadRowForTest(int rowIndex) => view.HoverDownloadRowForTest(rowIndex);
        public Rectangle DownloadButtonRectForTest(int rowIndex) => view.DownloadButtonRectForTest(rowIndex);
        public IReadOnlyDictionary<string, Rectangle> HitsForTest => view.HitsForTest;
        public IReadOnlyList<StreamHistoryEntry> RecentForTest => view.RecentForTest;
        public Rectangle RecentRowRectForTest(int row) => view.RecentRowRectForTest(row);
        public Rectangle RecentRemoveRectForTest(int row) => view.RecentRemoveRectForTest(row);
        public void ClickForTest(Point p) => view.ClickForTest(p);
        public void SetSearchTextForTest(string text) => view.SetSearchTextForTest(text);

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            MinimumSize = new Size(S(MinWidth), S(MinHeight));
            view.SetScale(s);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Owner != null) SetScale(Dpi.ForWindow(Handle));
            Theme.ApplyTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            view.FocusInitial();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                SetBounds(suggested.X, suggested.Y, suggested.Width, suggested.Height);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (view.HandleEscape()) return true;
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (WindowState == FormWindowState.Normal && Bounds.Width >= MinimumSize.Width && Bounds.Height >= MinimumSize.Height)
            {
                st.StreamWindow = Bounds;
                st.Save();
            }
            view.CancelPending();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                client.Dispose();
                stremio.Dispose();
            }
            base.Dispose(disposing);
        }

        void PickAndClose(string link)
        {
            if (string.IsNullOrWhiteSpace(link)) return;
            var cb = StreamSelected;
            Close();
            cb?.Invoke(link.Trim());
        }

        void PickStreamAndClose(StreamPick pick)
        {
            if (pick == null || string.IsNullOrWhiteSpace(pick.Url)) return;
            var cbPick = StreamPickSelected;
            var cbStr = StreamSelected;
            Close();
            if (cbPick != null) cbPick.Invoke(pick);
            else cbStr?.Invoke(pick.Url.Trim());
        }

        sealed class View : Control
        {
            const TextFormatFlags TitleWrapFlags =
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

            const TextFormatFlags TitleMeasureFlags =
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            const TextFormatFlags SingleClipL =
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

            const TextFormatFlags SingleClipR =
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

            readonly StreamForm f;
            float s;
            readonly SmoothScroller sc;
            readonly TextBox searchBox, mediaSearchBox, rssBox, addonBox, magnetBox;
            readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 250 };
            readonly System.Windows.Forms.Timer mediaDebounce = new System.Windows.Forms.Timer { Interval = 320 };
            readonly HintWindow hint;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

            Font fHeading, fTitle, fBody, fBold, fSmall, fBadge;
            StreamTab activeTab = StreamTab.Nyaa;
            float tabIndX = -1f, tabIndW = -1f;
            float viewT = 1f;                       // tab or screen switch: 0 -> 1 over ~170 ms (8px slide + fade)
            int lastViewKey = -1;

            // --- RSS tab state ---
            string rssError;
            NyaaCategory category = NyaaCategory.AnimeEnglish;
            bool trustedOnly;
            NyaaSort sort = NyaaSort.Seeders;
            string groupFilter = NyaaClient.GroupAll;
            bool sampleMode;
            List<NyaaItem> rawItems = new List<NyaaItem>();
            List<NyaaItem> shownItems = new List<NyaaItem>();
            long totalSeeds;
            bool loading;
            string statusMessage = "Search anime releases or paste a magnet link";
            CancellationTokenSource searchCts;

            // --- Movies & Series tab state ---
            MediaScreen mediaScreen = MediaScreen.Search;
            MediaFilter mediaFilter = MediaFilter.All;
            bool mediaSampleMode;
            bool addonBusy;
            string addonError;
            bool mediaLoading;
            string mediaStatus = "Search movies and series...";
            List<StremioCatalogItem> catalogRaw = new List<StremioCatalogItem>();
            List<StremioCatalogItem> catalogShown = new List<StremioCatalogItem>();
            StremioCatalogItem selectedMedia;
            StremioSeriesMeta seriesMeta;
            int selectedSeasonIdx;
            StremioEpisode selectedEpisode;
            List<StremioStream> streamItems = new List<StremioStream>();
            CancellationTokenSource mediaCts;
            CancellationTokenSource posterCts;
            readonly HashSet<string> posterInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // --- Shared dynamic list row metrics ---
            readonly List<int> rowTops = new List<int>();
            readonly List<int> rowHeights = new List<int>();
            readonly List<int> rowTitleHeights = new List<int>();
            readonly List<bool> rowTruncated = new List<bool>();
            int lastLayoutWidth = -1;
            int lastLayoutKey = -1;
            bool rowsDirty = true;

            string hoverKey, pressedKey, lastTipKey;
            int hoveredRow = -1;
            int hoveredDlRow = -1;
            int pressedDlRow = -1;
            Rectangle listArea, summaryRect, searchRect, clearRect, magnetInputRect, addonCardRect, addonInputRect, mediaHeaderRect;
            // --- Recently opened (shown while the search box is empty) ---
            List<StreamHistoryEntry> recent = new List<StreamHistoryEntry>();
            bool showingRecent, listIsRecent;
            Rectangle recentHeaderRect;
            int pressedRemoveRow = -1;
            bool hoveredRemove;
            int contentHeight;
            int titleLineH;

            bool HasAddons => f.st.StremioAddons != null && f.st.StremioAddons.Count > 0;
            bool HasFeed => f.st.EffectiveNyaaUrl.Length > 0;

            public View(StreamForm form)
            {
                f = form;
                s = form.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Bg;
                BuildFonts();
                hint = new HintWindow(s);
                sc = new SmoothScroller(this, () => contentHeight - listArea.Height) { S = v => S(v), TopInset = () => listArea.Y };

                searchBox = MakeInput(Theme.Card);
                searchBox.TextChanged += (o, e) =>
                {
                    sampleMode = false;
                    debounce.Stop();
                    if (searchBox.Text.Trim().Length == 0) _ = RunSearchAsync();
                    else
                    {
                        if (activeTab == StreamTab.Nyaa) debounce.Start();
                        if (rawItems.Count == 0) statusMessage = "Searching...";
                    }
                    SearchTextChanged();
                };
                searchBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        debounce.Stop();
                        e.SuppressKeyPress = true;
                        _ = RunSearchAsync();
                    }
                };
                Controls.Add(searchBox);

                mediaSearchBox = MakeInput(Theme.Card);
                mediaSearchBox.Visible = false;
                mediaSearchBox.TextChanged += (o, e) =>
                {
                    mediaSampleMode = false;
                    mediaDebounce.Stop();
                    if (mediaSearchBox.Text.Trim().Length == 0) _ = RunMediaSearchAsync();
                    else
                    {
                        if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen == MediaScreen.Search)
                            mediaDebounce.Start();
                        if (catalogRaw.Count == 0) mediaStatus = "Searching...";
                    }
                    SearchTextChanged();
                };
                mediaSearchBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        mediaDebounce.Stop();
                        e.SuppressKeyPress = true;
                        _ = RunMediaSearchAsync();
                    }
                };
                Controls.Add(mediaSearchBox);

                rssBox = MakeInput(Theme.CardSoft);
                rssBox.Visible = false;
                rssBox.TextChanged += (o, e) => { rssError = null; Invalidate(); };
                rssBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        SaveFeedFromCard();
                    }
                };
                Controls.Add(rssBox);

                addonBox = MakeInput(Theme.CardSoft);
                addonBox.Visible = false;
                addonBox.TextChanged += (o, e) => { addonError = null; Invalidate(); };
                addonBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        _ = AddAddonFromCardAsync();
                    }
                };
                Controls.Add(addonBox);

                magnetBox = MakeInput(Theme.CardSoft);
                magnetBox.Visible = false;
                magnetBox.TextChanged += (o, e) => Invalidate();
                magnetBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        SubmitMagnet();
                    }
                };
                Controls.Add(magnetBox);

                debounce.Tick += (o, e) => { debounce.Stop(); _ = RunSearchAsync(); };
                mediaDebounce.Tick += (o, e) => { mediaDebounce.Stop(); _ = RunMediaSearchAsync(); };
            }

            TextBox MakeInput(Color bg)
            {
                var box = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = bg,
                    ForeColor = Theme.Text,
                    Font = fBody,
                });
                box.GotFocus += (o, e) => Invalidate();
                box.LostFocus += (o, e) => Invalidate();
                return box;
            }

            int S(float v) => (int)Math.Round(v * s);
            int RowGap => S(6);

            void BuildFonts()
            {
                var o0 = fHeading; var o1 = fTitle; var o2 = fBody; var o3 = fBold; var o4 = fSmall; var o5 = fBadge;
                fHeading = Theme.UiSemi(12f, s);
                fTitle = Theme.UiSemi(9.75f, s);
                fBody = Theme.Ui(9.75f, s);
                fBold = Theme.UiSemi(9.25f, s);
                fSmall = Theme.Ui(8.5f, s);
                fBadge = Theme.UiSemi(8f, s);
                o0?.Dispose(); o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
                titleLineH = Math.Max(S(18), TextRenderer.MeasureText("Ay", fTitle, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height);
                rowsDirty = true;
            }

            public void SetScale(float newScale)
            {
                s = newScale;
                BuildFonts();
                hint.SetScale(newScale);
                searchBox.Font = fBody;
                mediaSearchBox.Font = fBody;
                rssBox.Font = fBody;
                addonBox.Font = fBody;
                magnetBox.Font = fBody;
                DoLayout();
                sc.Fit();
                Invalidate();
            }

            public IReadOnlyDictionary<string, Rectangle> HitsForTest { get { DoLayout(); return hits; } }

            public void HoverDownloadRowForTest(int rowIndex)
            {
                hoveredRow = rowIndex;
                hoveredDlRow = rowIndex;
                Invalidate();
            }

            public Rectangle DownloadButtonRectForTest(int rowIndex)
            {
                DoLayout();
                if (!IsDownloadableList || rowIndex < 0 || rowIndex >= rowTops.Count) return Rectangle.Empty;
                return RowDownloadRect(RowRectAt(rowIndex));
            }

            public void FocusInitial()
            {
                DoLayout();
                FocusActiveInput();
            }

            void FocusActiveInput()
            {
                if (activeTab == StreamTab.Magnet) { magnetBox.Focus(); magnetBox.SelectAll(); }
                else if (activeTab == StreamTab.Nyaa)
                {
                    if (!HasFeed) { PlaceInput(rssBox, addonInputRect, S(10), S(10), true); rssBox.Focus(); rssBox.SelectAll(); }
                    else { searchBox.Focus(); searchBox.SelectAll(); }
                }
                else if (activeTab == StreamTab.MoviesSeries)
                {
                    if (!HasAddons) { PlaceInput(addonBox, addonInputRect, S(10), S(10), true); addonBox.Focus(); addonBox.SelectAll(); }
                    else if (mediaScreen == MediaScreen.Search) { mediaSearchBox.Focus(); mediaSearchBox.SelectAll(); }
                }
            }

            public bool HandleEscape()
            {
                if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen != MediaScreen.Search)
                {
                    NavigateBack();
                    return true;
                }
                return false;
            }

            public void SetTab(StreamTab tab)
            {
                if (activeTab == tab) return;
                activeTab = tab;
                PopupMenu.CloseCurrent();
                hint.Cancel();
                hoveredRow = -1;
                hoveredDlRow = -1;
                pressedDlRow = -1;
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                FocusActiveInput();
                Invalidate();
            }

            public void SetSampleItems(IList<NyaaItem> items, string query)
            {
                debounce.Stop();
                activeTab = StreamTab.Nyaa;
                searchBox.Text = query ?? "";
                debounce.Stop();
                sampleMode = true;
                rawItems = items != null ? items.ToList() : new List<NyaaItem>();
                ApplyFilterAndSort();
                loading = false;
                statusMessage = shownItems.Count == 0 ? "No results found" : null;
                DoLayout();
                Invalidate();
            }

            public void SetGroupForTest(string group)
            {
                groupFilter = string.IsNullOrWhiteSpace(group) ? NyaaClient.GroupAll : group;
                ApplyFilterAndSort();
                DoLayout();
                Invalidate();
            }

            public void SetSortForTest(NyaaSort newSort)
            {
                sort = newSort;
                ApplyFilterAndSort();
                DoLayout();
                Invalidate();
            }

            public void SetMediaSearchSample(IList<StremioCatalogItem> items, string query, MediaFilter filter)
            {
                mediaDebounce.Stop();
                activeTab = StreamTab.MoviesSeries;
                mediaScreen = MediaScreen.Search;
                mediaFilter = filter;
                mediaSearchBox.Text = query ?? "";
                mediaDebounce.Stop();
                mediaSampleMode = true;
                catalogRaw = items != null ? items.ToList() : new List<StremioCatalogItem>();
                ApplyMediaFilter();
                mediaLoading = false;
                mediaStatus = catalogShown.Count == 0 ? "No results found" : null;
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            public void SetSeriesDetailSample(StremioCatalogItem show, StremioSeriesMeta meta, int seasonIdx)
            {
                mediaDebounce.Stop();
                activeTab = StreamTab.MoviesSeries;
                mediaScreen = MediaScreen.SeriesDetail;
                mediaSampleMode = true;
                selectedMedia = show;
                seriesMeta = meta;
                selectedSeasonIdx = meta != null && meta.Seasons.Count > 0 ? Math.Max(0, Math.Min(meta.Seasons.Count - 1, seasonIdx)) : 0;
                mediaLoading = false;
                mediaStatus = null;
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            public void SetStreamsSample(StremioCatalogItem item, StremioEpisode ep, IList<StremioStream> streams)
            {
                mediaDebounce.Stop();
                activeTab = StreamTab.MoviesSeries;
                mediaScreen = MediaScreen.Streams;
                mediaSampleMode = true;
                selectedMedia = item;
                selectedEpisode = ep;
                streamItems = streams != null ? streams.ToList() : new List<StremioStream>();
                mediaLoading = false;
                mediaStatus = streamItems.Count == 0 ? "No streams found" : null;
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            public void CancelPending()
            {
                debounce.Stop();
                mediaDebounce.Stop();
                CancelCts(ref searchCts);
                CancelCts(ref mediaCts);
                CancelCts(ref posterCts);
            }

            static void CancelCts(ref CancellationTokenSource cts)
            {
                var c = cts;
                cts = null;
                if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
            }

            // ---------------------------------------------------------------- RSS logic
            void ApplyFilterAndSort()
            {
                IEnumerable<NyaaItem> filtered = rawItems;
                if (!string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase))
                    filtered = filtered.Where(i => NyaaClient.MatchesGroupFilter(i, groupFilter));

                shownItems = NyaaClient.Sort(filtered, sort);
                long sum = 0;
                for (int i = 0; i < shownItems.Count; i++) sum += Math.Max(0, shownItems[i].Seeders);
                totalSeeds = sum;
                rowsDirty = true;
                sc.JumpTo(0);
            }

            void SelectGroup(string nextGroup)
            {
                string prev = groupFilter;
                if (string.Equals(prev, nextGroup, StringComparison.OrdinalIgnoreCase)) return;
                bool prevWasIndividual = NyaaClient.IsIndividualGroup(prev);
                bool nextIsIndividual = NyaaClient.IsIndividualGroup(nextGroup);
                groupFilter = nextGroup;

                string q = (searchBox.Text ?? "").Trim();
                if (!sampleMode && q.Length > 0 && (nextIsIndividual || prevWasIndividual))
                {
                    _ = RunSearchAsync();
                    return;
                }

                ApplyFilterAndSort();
                if (!loading && rawItems.Count > 0)
                    statusMessage = shownItems.Count == 0 ? "No results matching group \"" + groupFilter + "\"" : null;
                DoLayout();
                Invalidate();
            }

            async Task RunSearchAsync()
            {
                debounce.Stop();
                CancelCts(ref searchCts);
                string q = (searchBox.Text ?? "").Trim();
                if (q.Length == 0)
                {
                    rawItems.Clear();
                    shownItems.Clear();
                    totalSeeds = 0;
                    rowsDirty = true;
                    loading = false;
                    statusMessage = "Search anime releases or paste a magnet link";
                    Invalidate();
                    return;
                }

                var cts = new CancellationTokenSource();
                searchCts = cts;
                loading = true;
                statusMessage = "Searching...";
                Invalidate();

                try
                {
                    string effectiveQuery = NyaaClient.BuildEffectiveQuery(q, groupFilter);
                    var items = await f.client.SearchAsync(f.st.EffectiveNyaaUrl, effectiveQuery, category, trustedOnly, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    rawItems = items;
                    ApplyFilterAndSort();
                    loading = false;
                    if (shownItems.Count == 0)
                    {
                        statusMessage = !string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase)
                            ? "No results for \"" + q + "\" in " + groupFilter
                            : "No results for \"" + q + "\"";
                    }
                    else
                    {
                        statusMessage = null;
                    }
                    DoLayout();
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    loading = false;
                    rawItems.Clear();
                    shownItems.Clear();
                    totalSeeds = 0;
                    rowsDirty = true;
                    statusMessage = ex.Message.Contains("Rate limited") || ex.Message.Contains("HTTP")
                        ? ex.Message
                        : "Couldn't reach the search source. Check your connection or RSS URL in Settings.";
                    Invalidate();
                }
            }

            void SaveFeedFromCard()
            {
                string raw = (rssBox.Text ?? "").Trim();
                if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    rssError = "Paste a feed URL that starts with http:// or https://.";
                    Invalidate();
                    return;
                }
                f.st.NyaaUrl = raw;
                f.st.Save();
                rssBox.Text = "";
                rowsDirty = true;
                DoLayout();
                FocusActiveInput();
                Invalidate();
            }

            // ---------------------------------------------------------------- Movies & Series logic
            async Task AddAddonFromCardAsync()
            {
                if (addonBusy) return;
                string raw = (addonBox.Text ?? "").Trim();
                if (raw.Length == 0)
                {
                    addonError = "Paste a Stremio addon manifest URL first.";
                    Invalidate();
                    return;
                }

                addonBusy = true;
                addonError = null;
                Invalidate();

                CancelCts(ref mediaCts);
                var cts = new CancellationTokenSource();
                mediaCts = cts;

                try
                {
                    var manifest = await f.stremio.ValidateAddonAsync(raw, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;

                    if (f.st.StremioAddons == null) f.st.StremioAddons = new List<string>();
                    if (!f.st.StremioAddons.Any(u => string.Equals(u, manifest.BaseUrl, StringComparison.OrdinalIgnoreCase)))
                    {
                        f.st.StremioAddons.Add(manifest.BaseUrl);
                        f.st.Save();
                    }
                    addonBox.Text = "";
                    addonBusy = false;
                    addonError = null;
                    mediaScreen = MediaScreen.Search;
                    mediaStatus = "Search movies and series...";
                    DoLayout();
                    mediaSearchBox.Focus();
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    addonBusy = false;
                    addonError = ex.Message;
                    Invalidate();
                }
            }

            void ApplyMediaFilter()
            {
                IEnumerable<StremioCatalogItem> items = catalogRaw;
                if (mediaFilter == MediaFilter.Movies)
                    items = items.Where(i => !i.IsSeries);
                else if (mediaFilter == MediaFilter.Series)
                    items = items.Where(i => i.IsSeries);
                catalogShown = items.ToList();
                rowsDirty = true;
                sc.JumpTo(0);
            }

            async Task RunMediaSearchAsync()
            {
                mediaDebounce.Stop();
                CancelCts(ref mediaCts);
                CancelCts(ref posterCts);
                posterInFlight.Clear();

                string q = (mediaSearchBox.Text ?? "").Trim();
                if (q.Length == 0)
                {
                    catalogRaw.Clear();
                    catalogShown.Clear();
                    mediaLoading = false;
                    mediaStatus = "Search movies and series...";
                    rowsDirty = true;
                    Invalidate();
                    return;
                }

                var cts = new CancellationTokenSource();
                mediaCts = cts;
                mediaLoading = true;
                mediaStatus = "Searching...";
                rowsDirty = true;
                Invalidate();

                try
                {
                    var items = await f.stremio.SearchCatalogAsync(q, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    catalogRaw = items;
                    ApplyMediaFilter();
                    mediaLoading = false;
                    mediaStatus = catalogShown.Count == 0 ? "No movies or series found for \"" + q + "\"" : null;
                    DoLayout();
                    Invalidate();
                    StartPosterLoads(catalogShown);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    mediaLoading = false;
                    catalogRaw.Clear();
                    catalogShown.Clear();
                    rowsDirty = true;
                    mediaStatus = ex.Message;
                    Invalidate();
                }
            }

            void StartPosterLoads(IEnumerable<StremioCatalogItem> items)
            {
                if (mediaSampleMode) return;
                CancelCts(ref posterCts);
                posterInFlight.Clear();
                var cts = new CancellationTokenSource();
                posterCts = cts;
                var urls = items
                    .Select(i => i.PosterUrl)
                    .Where(u => !string.IsNullOrWhiteSpace(u) && f.stremio.GetCachedPoster(u) == null)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(24)
                    .ToList();
                foreach (var url in urls)
                {
                    if (!posterInFlight.Add(url)) continue;
                    _ = LoadPosterOneAsync(url, cts.Token);
                }
            }

            async Task LoadPosterOneAsync(string url, CancellationToken ct)
            {
                try
                {
                    var bmp = await f.stremio.FetchPosterAsync(url, ct);
                    if (bmp != null && !ct.IsCancellationRequested && !IsDisposed)
                        Invalidate();
                }
                catch { }
            }

            async Task OpenSeriesAsync(StremioCatalogItem show, int preferSeason = 0)
            {
                if (show == null) return;
                CancelCts(ref mediaCts);
                selectedMedia = show;
                selectedEpisode = null;
                seriesMeta = null;
                selectedSeasonIdx = 0;
                mediaScreen = MediaScreen.SeriesDetail;
                mediaLoading = true;
                mediaStatus = "Loading episodes...";
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();

                var cts = new CancellationTokenSource();
                mediaCts = cts;
                try
                {
                    var meta = await f.stremio.GetSeriesMetaAsync(show.ImdbId, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    seriesMeta = meta;
                    selectedSeasonIdx = SeasonIndex(meta, preferSeason);
                    mediaLoading = false;
                    mediaStatus = meta == null || meta.Seasons.Count == 0 ? "No episodes found for this series." : null;
                    rowsDirty = true;
                    DoLayout();
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    mediaLoading = false;
                    mediaStatus = ex.Message;
                    Invalidate();
                }
            }

            async Task OpenStreamsAsync(StremioCatalogItem item, StremioEpisode ep)
            {
                if (item == null) return;
                CancelCts(ref mediaCts);
                selectedMedia = item;
                selectedEpisode = ep;
                streamItems.Clear();
                mediaScreen = MediaScreen.Streams;
                mediaLoading = true;
                mediaStatus = "Finding streams...";
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();

                var cts = new CancellationTokenSource();
                mediaCts = cts;
                try
                {
                    string type = ep != null ? "series" : "movie";
                    string id = ep != null ? ep.StreamId(item.ImdbId) : item.ImdbId;
                    var list = await f.stremio.GetStreamsAsync(f.st.StremioAddons, type, id, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    streamItems = list;
                    mediaLoading = false;
                    mediaStatus = list.Count == 0 ? "No streams returned by your configured addon." : null;
                    rowsDirty = true;
                    DoLayout();
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    mediaLoading = false;
                    mediaStatus = ex.Message;
                    Invalidate();
                }
            }

            void NavigateBack()
            {
                CancelCts(ref mediaCts);
                hint.Cancel();
                mediaLoading = false;
                hoveredRow = -1;
                hoveredDlRow = -1;
                pressedDlRow = -1;
                if (mediaScreen == MediaScreen.Streams && selectedEpisode != null && seriesMeta != null)
                {
                    mediaScreen = MediaScreen.SeriesDetail;
                    mediaStatus = null;
                }
                else
                {
                    mediaScreen = MediaScreen.Search;
                    selectedEpisode = null;
                    mediaStatus = catalogShown.Count == 0
                        ? (string.IsNullOrWhiteSpace(mediaSearchBox.Text) ? "Search movies and series..." : "No results found")
                        : null;
                }
                rowsDirty = true;
                sc.JumpTo(0);
                DoLayout();
                if (mediaScreen == MediaScreen.Search) mediaSearchBox.Focus();
                Invalidate();
            }

            // ---------------------------------------------------------------- Magnet & RSS menus
            void SubmitMagnet(bool downloadAndSave = false)
            {
                string link = (magnetBox.Text ?? "").Trim();
                if (link.Length == 0) return;
                RecordLink(link);
                if (!downloadAndSave)
                {
                    f.PickAndClose(link);
                    return;
                }
                bool isDirectHttp = (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     link.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                                    !TorrEngine.IsTorrentUrl(link);
                f.PickStreamAndClose(new StreamPick
                {
                    Url = link,
                    IsDirectHttp = isDirectHttp,
                    DownloadAndSave = true,
                });
            }

            bool IsDownloadableList => !showingRecent && (
                (activeTab == StreamTab.Nyaa && HasFeed) ||
                (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen == MediaScreen.Streams));

            Rectangle RowRectAt(int index)
            {
                int rowW = listArea.Width - (contentHeight > listArea.Height ? S(10) : 0);
                int y = listArea.Y + rowTops[index] - sc.Value;
                return new Rectangle(listArea.X, y, rowW, rowHeights[index]);
            }

            Rectangle RowDownloadRect(Rectangle row)
            {
                int sz = S(30);
                return new Rectangle(row.Right - S(10) - sz, row.Y + (row.Height - sz) / 2, sz, sz);
            }

            void PickDownloadableRow(int row, bool downloadAndSave)
            {
                if (activeTab == StreamTab.Nyaa && row >= 0 && row < shownItems.Count)
                {
                    var item = shownItems[row];
                    string link = !string.IsNullOrEmpty(item.MagnetUri) ? item.MagnetUri : item.TorrentUrl;
                    if (string.IsNullOrWhiteSpace(link)) return;
                    RecordRelease(item, link);
                    if (!downloadAndSave)
                    {
                        f.PickAndClose(link);
                    }
                    else
                    {
                        f.PickStreamAndClose(new StreamPick
                        {
                            Url = link,
                            IsDirectHttp = false,
                            DisplayTitle = null,
                            SuggestedFileName = item.Title,
                            KnownSizeBytes = item.SizeBytes,
                            DownloadAndSave = true,
                        });
                    }
                }
                else if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen == MediaScreen.Streams && row >= 0 && row < streamItems.Count)
                {
                    var strm = streamItems[row];
                    RecordMedia(strm);
                    string display = StremioClient.FormatDisplayTitle(selectedMedia, selectedEpisode);
                    f.PickStreamAndClose(new StreamPick
                    {
                        IsDirectHttp = strm.IsDirect,
                        Url = strm.IsDirect ? strm.Url : strm.MagnetUri,
                        PreferredFileId = strm.IsDirect ? (int?)null : strm.PreferredTorrFileId,
                        DisplayTitle = display,
                        SuggestedFileName = !string.IsNullOrWhiteSpace(display) ? display : strm.CleanTitle,
                        KnownSizeBytes = strm.SizeBytes,
                        DownloadAndSave = downloadAndSave,
                    });
                }
            }

            void OpenRowContextMenu(int row, Point clientLoc)
            {
                hint.Cancel();
                var rows = new List<PopupItem>
                {
                    new PopupItem { Text = "Stream", Click = () => PickDownloadableRow(row, downloadAndSave: false) },
                    new PopupItem { Text = "Download & stream", Click = () => PickDownloadableRow(row, downloadAndSave: true) },
                };
                new PopupMenu(s, rows, 4, S(186)).OpenAt(this, new Rectangle(clientLoc, new Size(1, 1)), "rowctx");
            }

            void BrowseTorrent()
            {
                using (var d = new OpenFileDialog
                {
                    Title = "Open a .torrent file",
                    Filter = "Torrent files|*.torrent|All files|*.*",
                })
                {
                    if (d.ShowDialog(f) == DialogResult.OK)
                    {
                        RecordLink(d.FileName);
                        f.PickAndClose(d.FileName);
                    }
                }
            }

            void OpenSortMenu()
            {
                if (!hits.TryGetValue("sort", out var r) || PopupMenu.ShouldSwallowTrigger(this, "sort")) return;
                var rows = new List<PopupItem>
                {
                    new PopupItem { Text = "Seeders", Selected = sort == NyaaSort.Seeders, Click = () => { sort = NyaaSort.Seeders; ApplyFilterAndSort(); DoLayout(); Invalidate(); } },
                    new PopupItem { Text = "Downloads", Selected = sort == NyaaSort.Downloads, Click = () => { sort = NyaaSort.Downloads; ApplyFilterAndSort(); DoLayout(); Invalidate(); } },
                    new PopupItem { Text = "Newest", Selected = sort == NyaaSort.Newest, Click = () => { sort = NyaaSort.Newest; ApplyFilterAndSort(); DoLayout(); Invalidate(); } },
                    new PopupItem { Text = "Size", Selected = sort == NyaaSort.Size, Click = () => { sort = NyaaSort.Size; ApplyFilterAndSort(); DoLayout(); Invalidate(); } },
                };
                new PopupMenu(s, rows, 5, Math.Max(S(130), r.Width)).OpenAt(this, r, "sort");
            }

            void OpenGroupMenu()
            {
                if (!hits.TryGetValue("group", out var r) || PopupMenu.ShouldSwallowTrigger(this, "group")) return;
                var rows = new List<PopupItem>
                {
                    new PopupItem { Text = NyaaClient.GroupAll, Selected = string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase), Click = () => SelectGroup(NyaaClient.GroupAll) },
                    new PopupItem { Text = NyaaClient.GroupFamous, Selected = string.Equals(groupFilter, NyaaClient.GroupFamous, StringComparison.OrdinalIgnoreCase), Click = () => SelectGroup(NyaaClient.GroupFamous) },
                    PopupItem.Line(),
                };
                foreach (string grp in NyaaClient.GroupDropdownPicks)
                {
                    string pick = grp;
                    rows.Add(new PopupItem
                    {
                        Text = pick,
                        Selected = string.Equals(groupFilter, pick, StringComparison.OrdinalIgnoreCase),
                        Click = () => SelectGroup(pick),
                    });
                }
                new PopupMenu(s, rows, 11, Math.Max(S(150), r.Width)).OpenAt(this, r, "group");
            }

            string SortLabel => sort == NyaaSort.Downloads ? "Downloads"
                : sort == NyaaSort.Newest ? "Newest"
                : sort == NyaaSort.Size ? "Size"
                : "Seeders";

            int MeasureSingleWidth(string text, Font font) =>
                TextRenderer.MeasureText(text ?? "", font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

            int MeasureDropPillWidth(string text, int minW) =>
                Math.Max(S(minW), MeasureSingleWidth(text, fSmall) + S(32));

            // ---------------------------------------------------------------- Recently opened
            public static int SeasonIndex(StremioSeriesMeta meta, int season)
            {
                if (meta?.Seasons == null) return 0;
                int i = meta.Seasons.FindIndex(x => x.Number == season);
                return Math.Max(0, i);
            }

            // what this view's history area shows; empty while a search or a deeper screen is up
            void RefreshRecent()
            {
                bool eligible;
                if (activeTab == StreamTab.Nyaa) eligible = HasFeed && !sampleMode && searchBox.Text.Trim().Length == 0;
                else if (activeTab == StreamTab.MoviesSeries)
                    eligible = HasAddons && mediaScreen == MediaScreen.Search && !mediaSampleMode && mediaSearchBox.Text.Trim().Length == 0;
                else eligible = true;
                var all = eligible ? f.history.Items(activeTab) : new List<StreamHistoryEntry>();
                showingRecent = all.Count > 0;
                if (activeTab == StreamTab.MoviesSeries && mediaFilter != MediaFilter.All)
                    all = all.Where(e => e.IsSeries == (mediaFilter == MediaFilter.Series)).ToList();
                recent = all;
                if (showingRecent != listIsRecent)
                {
                    listIsRecent = showingRecent;
                    rowsDirty = true;
                }
            }

            void SearchTextChanged()
            {
                rowsDirty = true;
                hoveredRow = -1;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            public IReadOnlyList<StreamHistoryEntry> RecentForTest { get { DoLayout(); return recent; } }

            public Rectangle RecentRowRectForTest(int row)
            {
                DoLayout();
                return showingRecent && row >= 0 && row < rowTops.Count ? RowRectAt(row) : Rectangle.Empty;
            }

            public Rectangle RecentRemoveRectForTest(int row)
            {
                var r = RecentRowRectForTest(row);
                return r.IsEmpty ? r : RowRemoveRect(r);
            }

            public void ClickForTest(Point p)
            {
                OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));
                OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
                OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
            }

            public void SetSearchTextForTest(string text)
            {
                if (activeTab == StreamTab.MoviesSeries) { mediaSearchBox.Text = text; mediaDebounce.Stop(); }
                else { searchBox.Text = text; debounce.Stop(); }
            }

            // a "Recently opened" header with Clear on the right; returns where the list starts
            int LayoutRecentHeader(int pad, int top, int fullW)
            {
                recentHeaderRect = new Rectangle(pad + S(2), top, Math.Max(S(200), fullW - S(4)), S(28));
                int w = MeasureSingleWidth("Clear", fSmall) + S(22);
                hits["recent:clear"] = new Rectangle(recentHeaderRect.Right - w, top + S(2), w, S(24));
                return recentHeaderRect.Bottom + S(6);
            }

            Rectangle RowRemoveRect(Rectangle row)
            {
                int sz = S(26);
                return new Rectangle(row.Right - S(10) - sz, row.Y + (row.Height - sz) / 2, sz, sz);
            }

            void RecordRelease(NyaaItem item, string link)
            {
                string badges = string.Join(" · ", new[] { !string.IsNullOrEmpty(item.EpisodeBadge) ? item.EpisodeBadge : item.IsBatch ? "Batch" : null, item.Resolution, item.Group }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                f.history.Record(new StreamHistoryEntry
                {
                    Tab = StreamTab.Nyaa,
                    Key = !string.IsNullOrWhiteSpace(item.InfoHash) ? "btih:" + item.InfoHash.Trim().ToLowerInvariant() : StreamHistory.KeyForLink(link),
                    Title = item.Title,
                    Subtitle = badges.Length > 0 ? badges : "Torrent",
                    Link = link,
                });
            }

            void RecordLink(string link)
            {
                string t = link.Trim().Trim('"');
                string title = t;
                if (t.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    int at = t.IndexOf("&dn=", StringComparison.OrdinalIgnoreCase);
                    if (at >= 0)
                    {
                        string name = t.Substring(at + 4);
                        int end = name.IndexOf('&');
                        if (end >= 0) name = name.Substring(0, end);
                        try { title = Uri.UnescapeDataString(name.Replace('+', ' ')); } catch { title = name; }
                    }
                }
                else
                {
                    string tail = t.Split('?')[0].TrimEnd('/', '\\');
                    int slash = tail.LastIndexOfAny(new[] { '/', '\\' });
                    if (slash >= 0 && slash < tail.Length - 1) title = tail.Substring(slash + 1);
                }
                bool file = !t.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) && !UpNextQueue.IsUrl(t);
                bool torrent = !file && (t.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || TorrEngine.IsTorrentUrl(t));
                f.history.Record(new StreamHistoryEntry
                {
                    Tab = StreamTab.Magnet,
                    Key = StreamHistory.KeyForLink(t),
                    Title = string.IsNullOrWhiteSpace(title) ? t : title,
                    Subtitle = file ? "File" : torrent ? "Torrent" : "Link",
                    Link = t,
                });
            }

            void RecordMedia(StremioStream strm)
            {
                var item = selectedMedia;
                if (item == null) return;
                var ep = selectedEpisode;
                f.history.Record(new StreamHistoryEntry
                {
                    Tab = StreamTab.MoviesSeries,
                    Key = !string.IsNullOrWhiteSpace(item.ImdbId) ? item.ImdbId.Trim().ToLowerInvariant() : "name:" + (item.Name ?? "").ToLowerInvariant(),
                    Title = item.Name,
                    Subtitle = ep != null ? "S" + ep.Season.ToString("00", CultureInfo.InvariantCulture) + "E" + ep.Episode.ToString("00", CultureInfo.InvariantCulture) : "Movie",
                    Link = strm.IsDirect ? strm.Url : strm.MagnetUri,
                    FileIdx = strm.IsDirect ? (int?)null : strm.PreferredTorrFileId,
                    ImdbId = item.ImdbId,
                    MediaType = ep != null ? "series" : "movie",
                    Year = item.Year,
                    PosterUrl = !string.IsNullOrWhiteSpace(item.PosterUrl) ? item.PosterUrl : seriesMeta?.PosterUrl,
                    Season = ep?.Season ?? 0,
                    Episode = ep?.Episode ?? 0,
                });
            }

            void OpenRecent(StreamHistoryEntry e)
            {
                if (e.Tab == StreamTab.MoviesSeries)
                {
                    seriesMeta = null;
                    var item = new StremioCatalogItem { ImdbId = e.ImdbId, Type = e.MediaType, Name = e.Title, Year = e.Year, PosterUrl = e.PosterUrl };
                    if (e.IsSeries) _ = OpenSeriesAsync(item, e.Season);
                    else _ = OpenStreamsAsync(item, null);
                    return;
                }
                if (string.IsNullOrWhiteSpace(e.Link)) return;
                f.history.Record(e);          // back on top
                f.PickAndClose(e.Link);
            }

            void RemoveRecent(int row)
            {
                if (row < 0 || row >= recent.Count) return;
                f.history.Remove(activeTab, recent[row].Key);
                HistoryChanged();
            }

            void HistoryChanged()
            {
                hint.Cancel();
                hoveredRow = -1;
                rowsDirty = true;
                DoLayout();
                sc.Fit();
                Invalidate();
            }

            void StartRecentPosters()
            {
                if (activeTab != StreamTab.MoviesSeries || !showingRecent) return;
                foreach (var e in recent)
                {
                    string url = e.PosterUrl;
                    if (string.IsNullOrWhiteSpace(url) || f.stremio.GetCachedPoster(url) != null || !posterInFlight.Add(url)) continue;
                    if (posterCts == null) posterCts = new CancellationTokenSource();
                    _ = LoadPosterOneAsync(url, posterCts.Token);
                }
            }

            void DrawRecentHeader(Graphics g)
            {
                TextRenderer.DrawText(g, "Recently opened", fBold, new Rectangle(recentHeaderRect.X, recentHeaderRect.Y, Math.Max(0, recentHeaderRect.Width - S(80)), recentHeaderRect.Height), Theme.Sub, SingleClipL);
                var c = hits["recent:clear"];
                bool hot = hoverKey == "recent:clear";
                if (hot) Theme.Fill(g, c, pressedKey == "recent:clear" ? Theme.CardPress : Theme.CardHi, S(7));
                Theme.Stroke(g, new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1), Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(7), Math.Max(1, s));
                TextRenderer.DrawText(g, "Clear", fSmall, c, hot ? Theme.Text : Theme.Sub, Ux.C);
            }

            void DrawRecentList(Graphics g)
            {
                g.SetClip(listArea);
                if (recent.Count == 0)
                    TextRenderer.DrawText(g, mediaFilter == MediaFilter.Movies ? "No recent movies" : "No recent series", fBody, listArea, Theme.Dim, Ux.C);
                for (int i = 0; i < recent.Count && i < rowTops.Count; i++)
                {
                    var row = RowRectAt(i);
                    if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom) DrawRecentRow(g, recent[i], row, rowTitleHeights[i], i == hoveredRow);
                }
                if (contentHeight > listArea.Height) sc.DrawBar(g);
                g.ResetClip();
            }

            void DrawRecentRow(Graphics g, StreamHistoryEntry e, Rectangle r, int titleH, bool hover)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                var x = RowRemoveRect(r);
                int right = x.X - S(10);
                string age = StreamHistory.FormatRelativeTime(e.OpenedUtc, f.history.UtcNow());
                int ageW = MeasureSingleWidth(age, fSmall) + S(10);

                if (e.Tab == StreamTab.Magnet)          // compact: badge, name, time on one line
                {
                    int h = S(20);
                    int bx = DrawBadge(g, r.X + S(10), r.Y + (r.Height - h) / 2, h, right, e.Subtitle ?? "Torrent", Theme.CardSoft, Theme.Sub);
                    TextRenderer.DrawText(g, e.Title ?? "", fBody, new Rectangle(bx + S(2), r.Y, Math.Max(0, right - ageW - bx - S(2)), r.Height), Theme.Text, SingleClipL);
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(right - ageW, r.Y, ageW, r.Height), Theme.Dim, SingleClipR);
                }
                else if (e.Tab == StreamTab.MoviesSeries)
                {
                    var poster = new Rectangle(r.X + S(10), r.Y + (r.Height - S(68)) / 2, S(46), S(68));
                    DrawPosterThumb(g, e.PosterUrl, poster, e.IsSeries);
                    int tx = poster.Right + S(14);
                    var title = new Rectangle(tx, r.Y + S(16), Math.Max(S(60), right - tx), S(22));
                    TextRenderer.DrawText(g, e.Title ?? "", fTitle, title, Theme.Text, SingleClipL);
                    int by = title.Bottom + S(10), bh = S(19), max = right - ageW;
                    int bx = DrawBadge(g, tx, by, bh, max, e.IsSeries ? e.Subtitle ?? "Series" : "Movie", e.IsSeries ? Theme.AccentSoft : Theme.CardSoft, e.IsSeries ? Theme.Accent : Theme.Sub);
                    if (!string.IsNullOrWhiteSpace(e.Year)) bx = DrawBadge(g, bx, by, bh, max, e.Year, Theme.CardSoft, Theme.Sub);
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(bx, by, Math.Max(0, right - bx), bh), Theme.Dim, SingleClipR);
                }
                else
                {
                    var title = new Rectangle(r.X + S(12), r.Y + S(10), Math.Max(S(60), right - (r.X + S(12))), titleH);
                    TextRenderer.DrawText(g, e.Title ?? "", fTitle, title, Theme.Text, TitleWrapFlags);
                    int bx = r.X + S(12), by = title.Bottom + S(8), bh = S(20), max = right - ageW;
                    var badges = (e.Subtitle ?? "Torrent").Split(new[] { " · " }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < badges.Length; i++)
                        bx = DrawBadge(g, bx, by, bh, max, badges[i], i == 0 ? Theme.AccentSoft : Theme.CardSoft, i == 0 ? Theme.Accent : Theme.Sub);
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(bx, by, Math.Max(0, right - bx), bh), Theme.Dim, SingleClipR);
                }

                if (!hover) return;
                bool over = hoveredRemove;
                if (over) Theme.Fill(g, x, Color.FromArgb(60, Theme.Red), S(6));
                float cx = x.X + x.Width / 2f, cy = x.Y + x.Height / 2f, d = S(4);
                using (var pen = new Pen(over ? Theme.Red : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                }
            }

            // ---------------------------------------------------------------- Layout & row metrics
            List<StremioEpisode> CurrentSeasonEpisodes()
            {
                if (seriesMeta == null || seriesMeta.Seasons == null || seriesMeta.Seasons.Count == 0)
                    return null;
                int idx = Math.Max(0, Math.Min(seriesMeta.Seasons.Count - 1, selectedSeasonIdx));
                return seriesMeta.Seasons[idx].Episodes;
            }

            int ActiveRowCount()
            {
                if (showingRecent) return recent.Count;
                if (activeTab == StreamTab.Nyaa) return HasFeed ? shownItems.Count : 0;
                if (activeTab == StreamTab.MoviesSeries && HasAddons)
                {
                    if (mediaScreen == MediaScreen.Search) return catalogShown.Count;
                    if (mediaScreen == MediaScreen.SeriesDetail) return CurrentSeasonEpisodes()?.Count ?? 0;
                    if (mediaScreen == MediaScreen.Streams) return streamItems.Count;
                }
                return 0;
            }

            void RebuildRowMetrics()
            {
                int cardW = Math.Max(S(200), listArea.Width - S(10));
                int count = ActiveRowCount();
                int layoutKey = ((int)activeTab * 100000) + ((int)mediaScreen * 10000) + count + (showingRecent ? 1000 : 0);
                if (!rowsDirty && lastLayoutWidth == cardW && lastLayoutKey == layoutKey) return;

                rowTops.Clear();
                rowHeights.Clear();
                rowTitleHeights.Clear();
                rowTruncated.Clear();

                int y = 0;
                int maxTwoLines = titleLineH * 2;

                if (showingRecent)
                {
                    int titleW = Math.Max(S(120), cardW - S(62));
                    for (int i = 0; i < recent.Count; i++)
                    {
                        int th = titleLineH + S(1), rh = S(44);
                        bool trunc = false;
                        if (activeTab == StreamTab.Nyaa)
                        {
                            int measured = TextRenderer.MeasureText(recent[i].Title ?? "", fTitle, new Size(titleW, int.MaxValue), TitleMeasureFlags).Height;
                            if (measured > titleLineH + S(4)) th = maxTwoLines + S(2);
                            trunc = measured > maxTwoLines + S(4);
                            rh = S(10) + th + S(8) + S(20) + S(10);
                        }
                        else if (activeTab == StreamTab.MoviesSeries) rh = S(86);
                        else trunc = MeasureSingleWidth(recent[i].Title, fBody) > cardW - S(180);
                        rowTops.Add(y);
                        rowHeights.Add(rh);
                        rowTitleHeights.Add(th);
                        rowTruncated.Add(trunc);
                        y += rh + (activeTab == StreamTab.Magnet ? S(4) : RowGap);
                    }
                }
                else if (activeTab == StreamTab.Nyaa)
                {
                    int titleW = Math.Max(S(120), cardW - S(62));
                    for (int i = 0; i < shownItems.Count; i++)
                    {
                        string title = shownItems[i].Title ?? "";
                        int measured = TextRenderer.MeasureText(title, fTitle, new Size(titleW, int.MaxValue), TitleMeasureFlags).Height;
                        bool twoLines = measured > titleLineH + S(4);
                        bool trunc = measured > maxTwoLines + S(4);
                        int th = twoLines ? maxTwoLines + S(2) : titleLineH + S(1);
                        int rh = S(10) + th + S(8) + S(20) + S(10);

                        rowTops.Add(y);
                        rowHeights.Add(rh);
                        rowTitleHeights.Add(th);
                        rowTruncated.Add(trunc);
                        y += rh + RowGap;
                    }
                }
                else if (activeTab == StreamTab.MoviesSeries && HasAddons)
                {
                    if (mediaScreen == MediaScreen.Search)
                    {
                        int rh = S(86);
                        for (int i = 0; i < catalogShown.Count; i++)
                        {
                            rowTops.Add(y);
                            rowHeights.Add(rh);
                            rowTitleHeights.Add(titleLineH);
                            rowTruncated.Add(false);
                            y += rh + RowGap;
                        }
                    }
                    else if (mediaScreen == MediaScreen.SeriesDetail)
                    {
                        var eps = CurrentSeasonEpisodes();
                        int rh = S(46);
                        int n = eps?.Count ?? 0;
                        for (int i = 0; i < n; i++)
                        {
                            rowTops.Add(y);
                            rowHeights.Add(rh);
                            rowTitleHeights.Add(titleLineH);
                            rowTruncated.Add(false);
                            y += rh + RowGap;
                        }
                    }
                    else if (mediaScreen == MediaScreen.Streams)
                    {
                        int titleW = Math.Max(S(120), cardW - S(62));
                        for (int i = 0; i < streamItems.Count; i++)
                        {
                            string title = streamItems[i].CleanTitle ?? "";
                            int measured = TextRenderer.MeasureText(title, fBody, new Size(titleW, int.MaxValue), TitleMeasureFlags).Height;
                            bool twoLines = measured > titleLineH + S(4);
                            bool trunc = measured > maxTwoLines + S(4);
                            int th = twoLines ? maxTwoLines + S(2) : titleLineH + S(1);
                            int rh = S(10) + S(21) + S(8) + th + S(10);

                            rowTops.Add(y);
                            rowHeights.Add(rh);
                            rowTitleHeights.Add(th);
                            rowTruncated.Add(trunc);
                            y += rh + RowGap;
                        }
                    }
                }

                contentHeight = y;
                lastLayoutWidth = cardW;
                lastLayoutKey = layoutKey;
                rowsDirty = false;
            }

            void PlaceInput(TextBox box, Rectangle host, int leftPad, int rightPad, bool visible)
            {
                box.Visible = visible;
                if (!visible) return;
                int bh = box.PreferredHeight;
                int bx = host.X + leftPad;
                int bw = Math.Max(S(60), host.Width - leftPad - rightPad);
                int by = host.Y + (host.Height - bh) / 2;
                if (box.Left != bx || box.Top != by || box.Width != bw || box.Height != bh)
                    box.SetBounds(bx, by, bw, bh);
            }

            // the centred paste-a-URL card shown while a tab has no source yet
            void LayoutSetupCard(int contentTop, int pad, int fullW, TextBox box, string buttonKey)
            {
                int cardW = Math.Min(S(540), fullW);
                int cardH = S(214);
                int cardX = (Width - cardW) / 2;
                int cardY = contentTop + Math.Max(S(16), (Height - contentTop - pad - cardH) / 2 - S(16));
                addonCardRect = new Rectangle(cardX, cardY, cardW, cardH);

                int innerPad = S(22);
                int inputY = cardY + S(74);
                int btnW = S(110);
                addonInputRect = new Rectangle(cardX + innerPad, inputY, Math.Max(S(120), cardW - innerPad * 2 - btnW - S(10)), S(36));
                hits[buttonKey] = new Rectangle(addonInputRect.Right + S(10), inputY, btnW, S(36));

                PlaceInput(box, addonInputRect, S(10), S(10), box.Focused || !string.IsNullOrEmpty(box.Text));
                listArea = Rectangle.Empty;
                contentHeight = 0;
            }

            void DoLayout()
            {
                hits.Clear();
                int pad = S(16);
                int topY = S(12);
                int tabBarH = S(34);

                // Top segmented tabs: RSS | Movies & Series | Magnet / File
                int t1W = Math.Max(S(112), MeasureSingleWidth("RSS", fBold) + S(24));
                int t2W = Math.Max(S(128), MeasureSingleWidth("Movies & Series", fBold) + S(24));
                int t3W = Math.Max(S(108), MeasureSingleWidth("Magnet / File", fBold) + S(24));
                int tabGap = S(4);
                int tx = pad + S(3);
                hits["tab:nyaa"] = new Rectangle(tx, topY + S(3), t1W, tabBarH - S(6));
                tx += t1W + tabGap;
                hits["tab:media"] = new Rectangle(tx, topY + S(3), t2W, tabBarH - S(6));
                tx += t2W + tabGap;
                hits["tab:magnet"] = new Rectangle(tx, topY + S(3), t3W, tabBarH - S(6));

                int contentTop = topY + tabBarH + S(12);
                int fullW = Math.Max(S(240), Width - pad * 2);

                summaryRect = Rectangle.Empty;
                searchRect = Rectangle.Empty;
                clearRect = Rectangle.Empty;
                magnetInputRect = Rectangle.Empty;
                addonCardRect = Rectangle.Empty;
                addonInputRect = Rectangle.Empty;
                mediaHeaderRect = Rectangle.Empty;
                recentHeaderRect = Rectangle.Empty;
                RefreshRecent();

                if (activeTab != StreamTab.Nyaa || HasFeed) rssBox.Visible = false;

                if (activeTab == StreamTab.Nyaa && !HasFeed)
                {
                    searchBox.Visible = false;
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;
                    magnetBox.Visible = false;
                    LayoutSetupCard(contentTop, pad, fullW, rssBox, "rss:save");
                }
                else if (activeTab == StreamTab.Nyaa)
                {
                    searchRect = new Rectangle(pad, contentTop, fullW, S(36));
                    clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
                    if (!string.IsNullOrEmpty(searchBox.Text)) hits["search:clear"] = clearRect;

                    PlaceInput(searchBox, searchRect, S(32), S(34), true);
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;
                    magnetBox.Visible = false;

                    int filterY = searchRect.Bottom + S(10);
                    int filterH = S(28);
                    int cx = pad;
                    hits["cat:anime"] = new Rectangle(cx, filterY, S(88), filterH);
                    cx += S(90);
                    hits["cat:all"] = new Rectangle(cx, filterY, S(44), filterH);
                    cx += S(54);
                    hits["filter:trusted"] = new Rectangle(cx, filterY, S(80), filterH);

                    int sortW = MeasureDropPillWidth("Sort: " + SortLabel, 114);
                    int sortX = Width - pad - sortW;
                    hits["sort"] = new Rectangle(sortX, filterY, sortW, filterH);

                    int groupW = MeasureDropPillWidth("Group: " + groupFilter, 108);
                    int groupX = Math.Max(cx + S(88), sortX - S(8) - groupW);
                    groupW = Math.Max(S(78), sortX - S(8) - groupX);
                    hits["group"] = new Rectangle(groupX, filterY, groupW, filterH);

                    int summaryTop = filterY + filterH + S(8);
                    int summaryH = !showingRecent && shownItems.Count > 0 && !loading ? S(18) : 0;
                    summaryRect = summaryH > 0
                        ? new Rectangle(pad + S(2), summaryTop, Math.Max(S(200), fullW - S(4)), summaryH)
                        : Rectangle.Empty;

                    int listTop = summaryH > 0 ? summaryRect.Bottom + S(6) : filterY + filterH + S(12);
                    if (showingRecent) listTop = LayoutRecentHeader(pad, filterY + filterH + S(8), fullW);
                    listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));
                    RebuildRowMetrics();
                }
                else if (activeTab == StreamTab.MoviesSeries)
                {
                    searchBox.Visible = false;
                    magnetBox.Visible = false;

                    if (!HasAddons)
                    {
                        mediaSearchBox.Visible = false;
                        LayoutSetupCard(contentTop, pad, fullW, addonBox, "addon:add");
                    }
                    else if (mediaScreen == MediaScreen.Search)
                    {
                        addonBox.Visible = false;
                        searchRect = new Rectangle(pad, contentTop, fullW, S(36));
                        clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
                        if (!string.IsNullOrEmpty(mediaSearchBox.Text)) hits["media:clear"] = clearRect;

                        PlaceInput(mediaSearchBox, searchRect, S(32), S(34), true);

                        int filterY = searchRect.Bottom + S(10);
                        int filterH = S(28);
                        int fx = pad + S(2);
                        hits["mfilter:all"] = new Rectangle(fx, filterY, S(50), filterH);
                        fx += S(52);
                        hits["mfilter:movies"] = new Rectangle(fx, filterY, S(68), filterH);
                        fx += S(70);
                        hits["mfilter:series"] = new Rectangle(fx, filterY, S(64), filterH);

                        int listTop = filterY + filterH + S(12);
                        if (showingRecent) listTop = LayoutRecentHeader(pad, filterY + filterH + S(8), fullW);
                        listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));
                        RebuildRowMetrics();
                    }
                    else if (mediaScreen == MediaScreen.SeriesDetail)
                    {
                        mediaSearchBox.Visible = false;
                        addonBox.Visible = false;

                        mediaHeaderRect = new Rectangle(pad, contentTop, fullW, S(68));
                        hits["media:back"] = new Rectangle(mediaHeaderRect.X + S(10), mediaHeaderRect.Y + (mediaHeaderRect.Height - S(30)) / 2, S(74), S(30));

                        int seasonY = mediaHeaderRect.Bottom + S(10);
                        int pillH = S(28);
                        int sx = pad;
                        int sy = seasonY;
                        if (seriesMeta != null && seriesMeta.Seasons.Count > 0)
                        {
                            for (int i = 0; i < seriesMeta.Seasons.Count; i++)
                            {
                                string lbl = seriesMeta.Seasons[i].Label;
                                int pw = Math.Max(S(44), MeasureSingleWidth(lbl, fBold) + S(20));
                                if (sx + pw > Width - pad && sx > pad)
                                {
                                    sx = pad;
                                    sy += pillH + S(6);
                                }
                                hits["season:" + i.ToString(CultureInfo.InvariantCulture)] = new Rectangle(sx, sy, pw, pillH);
                                sx += pw + S(6);
                            }
                            seasonY = sy + pillH + S(10);
                        }

                        listArea = new Rectangle(pad, seasonY, fullW, Math.Max(S(100), Height - seasonY - pad));
                        RebuildRowMetrics();
                    }
                    else // MediaScreen.Streams
                    {
                        mediaSearchBox.Visible = false;
                        addonBox.Visible = false;

                        mediaHeaderRect = new Rectangle(pad, contentTop, fullW, S(54));
                        hits["media:back"] = new Rectangle(mediaHeaderRect.X + S(10), mediaHeaderRect.Y + (mediaHeaderRect.Height - S(30)) / 2, S(74), S(30));

                        int listTop = mediaHeaderRect.Bottom + S(10);
                        listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));
                        RebuildRowMetrics();
                    }
                }
                else // StreamTab.Magnet
                {
                    searchBox.Visible = false;
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;

                    int cardY = contentTop + S(4);
                    magnetInputRect = new Rectangle(pad + S(16), cardY + S(44), fullW - S(32), S(36));
                    PlaceInput(magnetBox, magnetInputRect, S(10), S(10), true);

                    int btnY = magnetInputRect.Bottom + S(14);
                    hits["magnet:play"] = new Rectangle(pad + S(16), btnY, S(114), S(34));
                    hits["magnet:download"] = new Rectangle(pad + S(140), btnY, S(168), S(34));
                    hits["magnet:browse"] = new Rectangle(pad + S(318), btnY, S(166), S(34));
                    if (showingRecent)
                    {
                        int listTop = LayoutRecentHeader(pad, S(62) + S(150) + S(14), fullW);
                        listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(60), Height - listTop - pad));
                        RebuildRowMetrics();
                    }
                    else
                    {
                        listArea = Rectangle.Empty;
                        contentHeight = 0;
                    }
                }
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                rowsDirty = true;
                DoLayout();
                sc.Fit();
                Invalidate();
            }

            // ---------------------------------------------------------------- Painting
            protected override void OnPaint(PaintEventArgs e)
            {
                DoLayout();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                DrawTopTabs(g);

                int viewKey = (int)activeTab * 10 + (int)mediaScreen;
                if (viewKey != lastViewKey)
                {
                    bool first = lastViewKey < 0;
                    lastViewKey = viewKey;
                    if (!first)
                    {
                        viewT = 0f;
                        Motion.To(this, "view", 0f, 1f, 170, v => { viewT = v; Invalidate(); }, Motion.EaseOut);
                    }
                }
                float slideY = S(8) * (1f - viewT);
                if (slideY > 0.1f) g.TranslateTransform(0, slideY);
                if (activeTab == StreamTab.Nyaa) DrawNyaaTab(g);
                else if (activeTab == StreamTab.MoviesSeries) DrawMoviesSeriesTab(g);
                else DrawMagnetTab(g);
                StartRecentPosters();
                if (slideY > 0.1f) g.ResetTransform();
                if (viewT < 0.999f)
                {
                    int fadeTop = hits["tab:magnet"].Bottom + S(8);
                    using (var fade = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1f - viewT)), Theme.Bg)))
                        g.FillRectangle(fade, 0, fadeTop, Width, Math.Max(0, Height - fadeTop));
                }            }

            void DrawTopTabs(Graphics g)
            {
                var t1 = hits["tab:nyaa"];
                var t2 = hits["tab:media"];
                var t3 = hits["tab:magnet"];
                var tabsBg = Rectangle.Inflate(Rectangle.Union(Rectangle.Union(t1, t2), t3), S(3), S(3));
                Surface.DrawRecessedField(g, tabsBg, S(9), s);

                if (hoverKey == "tab:nyaa" && activeTab != StreamTab.Nyaa) Theme.Fill(g, t1, Theme.CardHi, S(7));
                if (hoverKey == "tab:media" && activeTab != StreamTab.MoviesSeries) Theme.Fill(g, t2, Theme.CardHi, S(7));
                if (hoverKey == "tab:magnet" && activeTab != StreamTab.Magnet) Theme.Fill(g, t3, Theme.CardHi, S(7));

                var targetTab = activeTab == StreamTab.Nyaa ? t1 : activeTab == StreamTab.MoviesSeries ? t2 : t3;
                if (tabIndX < 0f || tabIndW < 0f) { tabIndX = targetTab.X; tabIndW = targetTab.Width; }
                else
                {
                    if (Math.Abs(tabIndX - targetTab.X) > 0.5f)
                        Motion.SpringTo(this, "tabx", tabIndX, targetTab.X, v => { tabIndX = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.84f, epsilon: 0.2f);
                    if (Math.Abs(tabIndW - targetTab.Width) > 0.5f)
                        Motion.SpringTo(this, "tabw", tabIndW, targetTab.Width, v => { tabIndW = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.9f, epsilon: 0.2f);
                }
                Theme.FillAccent(g, new RectangleF(tabIndX, targetTab.Y, tabIndW, targetTab.Height), S(7), topHighlight: true);

                TextRenderer.DrawText(g, "RSS", fBold, t1, activeTab == StreamTab.Nyaa ? Theme.Ink : Theme.Sub, Ux.C);
                TextRenderer.DrawText(g, "Movies & Series", fBold, t2, activeTab == StreamTab.MoviesSeries ? Theme.Ink : Theme.Sub, Ux.C);
                TextRenderer.DrawText(g, "Magnet / File", fBold, t3, activeTab == StreamTab.Magnet ? Theme.Ink : Theme.Sub, Ux.C);
            }

            void DrawSearchBar(Graphics g, Rectangle r, TextBox box, string placeholder, string clearKey)
            {
                bool focused = box.Focused;
                float focusT = TextInputs.FocusAmount(box);
                var sr = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                Surface.DrawRecessedField(g, r, S(9), s, 0f, focusT);

                float ix = r.X + S(12), iy = r.Y + r.Height / 2f - S(6);
                using (var pen = new Pen(Motion.Lerp(Theme.Sub, Theme.Accent, focusT), Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(pen, ix, iy, S(9.5f), S(9.5f));
                    g.DrawLine(pen, ix + S(8.2f), iy + S(8.2f), ix + S(12), iy + S(12));
                }

                if (string.IsNullOrEmpty(box.Text) && !focused)
                    TextRenderer.DrawText(g, placeholder, fBody, new Rectangle(r.X + S(32), r.Y, r.Width - S(42), r.Height), Theme.Dim, SingleClipL);

                if (!string.IsNullOrEmpty(box.Text))
                {
                    if (hoverKey == clearKey) Theme.Fill(g, clearRect, Theme.CardHi, clearRect.Height / 2f);
                    float cx = clearRect.X + clearRect.Width / 2f, cy = clearRect.Y + clearRect.Height / 2f, rad = S(3.8f);
                    using (var pen = new Pen(hoverKey == clearKey ? Theme.Text : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, cx - rad, cy - rad, cx + rad, cy + rad);
                        g.DrawLine(pen, cx + rad, cy - rad, cx - rad, cy + rad);
                    }
                }
            }

            void DrawDropPill(Graphics g, Rectangle r, string text, bool hover, bool activeTint)
            {
                Color bg = activeTint ? (hover ? Theme.CardHover : Theme.AccentSoft) : (hover ? Theme.CardHover : Theme.Card);
                Color edge = activeTint ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
                Color fg = activeTint ? Theme.Accent : Theme.Text;
                Theme.Fill(g, r, bg, S(8));
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, text, fSmall, new Rectangle(r.X + S(10), r.Y, Math.Max(0, r.Width - S(24)), r.Height), fg, SingleClipL);
                using (var fGlyph = Theme.Icons(7f, s))
                    Theme.Glyph(g, "", fGlyph, new Rectangle(r.Right - S(20), r.Y, S(16), r.Height), activeTint ? Theme.Accent : Theme.Sub);
            }

            void DrawFilterPill(Graphics g, Rectangle r, string text, bool active, bool hover)
            {
                if (active) Theme.Fill(g, r, Theme.Accent, S(6));
                else if (hover) Theme.Fill(g, r, Theme.CardHi, S(6));
                TextRenderer.DrawText(g, text, fSmall, r, active ? Theme.Ink : Theme.Sub, Ux.C);
            }

            void DrawBackPill(Graphics g, Rectangle r, bool hover, bool pressed)
            {
                Color bg = pressed ? Theme.CardHover : hover ? Theme.CardHi : Theme.Card;
                Theme.Fill(g, r, bg, S(8));
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1),
                    hover ? Theme.Border : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, "< Back", fBold, r, Theme.Text, Ux.C);
            }

            // --- RSS Tab Painting ---
            void DrawNyaaTab(Graphics g)
            {
                if (!HasFeed)
                {
                    DrawSetupCard(g, "Add an RSS search feed", "Paste an RSS feed URL using {query} for the search term.",
                        rssBox, "https://.../rss?q={query}", "rss:save", "Add feed", true, rssError,
                        "Change or clear it anytime in Settings > Streaming.");
                    return;
                }

                DrawSearchBar(g, searchRect, searchBox, "Search anime releases...", "search:clear");

                var ca = hits["cat:anime"];
                var call = hits["cat:all"];
                var catBg = Rectangle.Inflate(Rectangle.Union(ca, call), S(2), S(2));
                Theme.Fill(g, catBg, Theme.CardSoft, S(8));
                DrawFilterPill(g, ca, "Anime (EN)", category == NyaaCategory.AnimeEnglish, hoverKey == "cat:anime");
                DrawFilterPill(g, call, "All", category == NyaaCategory.All, hoverKey == "cat:all");

                var tr = hits["filter:trusted"];
                Theme.Fill(g, tr, trustedOnly ? Theme.AccentSoft : hoverKey == "filter:trusted" ? Theme.CardHi : Theme.Card, S(8));
                Theme.Stroke(g, new RectangleF(tr.X + 0.5f, tr.Y + 0.5f, tr.Width - 1, tr.Height - 1),
                    trustedOnly ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, trustedOnly ? "✓ Trusted" : "Trusted", fSmall, tr, trustedOnly ? Theme.Accent : Theme.Sub, Ux.C);

                bool groupActive = !string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase);
                DrawDropPill(g, hits["group"], "Group: " + groupFilter, hoverKey == "group", groupActive);
                DrawDropPill(g, hits["sort"], "Sort: " + SortLabel, hoverKey == "sort", false);

                if (!summaryRect.IsEmpty)
                {
                    string countWord = shownItems.Count == 1 ? "1 result" : shownItems.Count.ToString("N0", CultureInfo.InvariantCulture) + " results";
                    string seedWord = totalSeeds.ToString("N0", CultureInfo.InvariantCulture) + " total seeds";
                    TextRenderer.DrawText(g, countWord + " · " + seedWord, fSmall, summaryRect, Theme.Dim, SingleClipL);
                }

                if (showingRecent)
                {
                    DrawRecentHeader(g);
                    DrawRecentList(g);
                    return;
                }

                g.SetClip(listArea);
                if (shownItems.Count == 0)
                {
                    string msg = loading ? "Searching..." : (statusMessage ?? "No results found");
                    TextRenderer.DrawText(g, msg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int rowW = listArea.Width - (contentHeight > listArea.Height ? S(10) : 0);
                    for (int i = 0; i < shownItems.Count; i++)
                    {
                        int y = listArea.Y + rowTops[i] - sc.Value;
                        int h = rowHeights[i];
                        var row = new Rectangle(listArea.X, y, rowW, h);
                        if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom)
                            DrawNyaaRow(g, shownItems[i], row, rowTitleHeights[i], i == hoveredRow, i == hoveredDlRow, i == pressedDlRow);
                    }
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawNyaaRow(Graphics g, NyaaItem item, Rectangle r, int titleH, bool hover, bool dlHover, bool dlPressed)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                var dlRect = RowDownloadRect(r);
                int contentRight = dlRect.X - S(10);

                var titleRect = new Rectangle(r.X + S(12), r.Y + S(10), Math.Max(S(60), contentRight - (r.X + S(12))), titleH);
                TextRenderer.DrawText(g, item.Title ?? "", fTitle, titleRect, Theme.Text, TitleWrapFlags);

                int bx = r.X + S(12);
                int by = titleRect.Bottom + S(8);
                int bh = S(20);

                string age = NyaaClient.FormatAge(item.PubDateUtc);
                int ageW = string.IsNullOrEmpty(age) ? 0 : MeasureSingleWidth(age, fSmall) + S(10);
                int maxBadgeRight = contentRight - ageW;

                string epBadge = !string.IsNullOrEmpty(item.EpisodeBadge) ? item.EpisodeBadge : (item.IsBatch ? "Batch" : null);
                if (!string.IsNullOrEmpty(epBadge))
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, epBadge, Theme.AccentSoft, Theme.Accent);
                if (!string.IsNullOrEmpty(item.Resolution))
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, item.Resolution, Theme.CardSoft, Theme.Text);
                if (!string.IsNullOrEmpty(item.SizeText))
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, item.SizeText, Theme.CardSoft, Theme.Sub);

                string seedText = item.Seeders.ToString(CultureInfo.InvariantCulture) + (item.Seeders == 1 ? " seed" : " seeds");
                bx = DrawBadge(g, bx, by, bh, maxBadgeRight, seedText, Color.FromArgb(30, SeedGreen), SeedGreen);

                if (item.Downloads > 0)
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, NyaaClient.FormatCompactCount(item.Downloads) + " done", Theme.CardSoft, Theme.Sub);
                if (item.Trusted)
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, "✓ Trusted", Theme.AccentSoft, Theme.Accent);

                if (!string.IsNullOrEmpty(age))
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(bx, by, Math.Max(0, contentRight - bx), bh), Theme.Dim, SingleClipR);

                DrawDownloadIconButton(g, dlRect, hover, dlHover, dlPressed);
            }

            // --- Movies & Series Tab Painting ---
            void DrawMoviesSeriesTab(Graphics g)
            {
                if (!HasAddons)
                {
                    DrawAddonSetupCard(g);
                    return;
                }

                if (mediaScreen == MediaScreen.Search) DrawMediaSearchView(g);
                else if (mediaScreen == MediaScreen.SeriesDetail) DrawSeriesDetailView(g);
                else DrawStreamsView(g);
            }

            void DrawAddonSetupCard(Graphics g)
            {
                DrawSetupCard(g, "Connect a Stremio addon", "Paste a Stremio addon manifest URL to stream movies and series.",
                    addonBox, "https://.../manifest.json or stremio://...", "addon:add", addonBusy ? "Checking..." : "Add addon", !addonBusy, addonError,
                    "Supports both P2P and Debrid addon links. Manage addons anytime in Settings > Streaming.");
            }

            void DrawSetupCard(Graphics g, string title, string subtitle, TextBox box, string placeholder,
                string buttonKey, string buttonText, bool idle, string error, string note)
            {
                var c = addonCardRect;
                Theme.Fill(g, c, Theme.Card, S(12));
                Theme.Stroke(g, new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1),
                    Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(12), Math.Max(1, s));

                int pad = S(22);
                TextRenderer.DrawText(g, title, fHeading,
                    new Rectangle(c.X + pad, c.Y + S(20), c.Width - pad * 2, S(24)), Theme.Text, SingleClipL);
                TextRenderer.DrawText(g, subtitle, fSmall,
                    new Rectangle(c.X + pad, c.Y + S(46), c.Width - pad * 2, S(20)), Theme.Sub, SingleClipL);

                var addonSr = new RectangleF(addonInputRect.X + 0.5f, addonInputRect.Y + 0.5f, addonInputRect.Width - 1, addonInputRect.Height - 1);
                Theme.Fill(g, addonInputRect, Theme.CardSoft, S(8));
                Theme.Stroke(g, addonSr, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                float addonFocusT = TextInputs.FocusAmount(box);
                if (addonFocusT > 0.01f) Theme.DrawFocusRing(g, addonSr, S(8), addonFocusT, s);

                if (string.IsNullOrEmpty(box.Text) && !box.Focused)
                    TextRenderer.DrawText(g, placeholder, fBody,
                        new Rectangle(addonInputRect.X + S(10), addonInputRect.Y, addonInputRect.Width - S(20), addonInputRect.Height), Theme.Dim, SingleClipL);

                bool canAdd = idle && !string.IsNullOrWhiteSpace(box.Text);
                DrawButton(g, hits[buttonKey], buttonText, true, hoverKey == buttonKey, pressedKey == buttonKey, canAdd);

                int noteY = addonInputRect.Bottom + S(14);
                if (!string.IsNullOrEmpty(error))
                {
                    TextRenderer.DrawText(g, error, fSmall,
                        new Rectangle(c.X + pad, noteY, c.Width - pad * 2, S(20)), ErrorCoral, SingleClipL);
                    noteY += S(22);
                }

                TextRenderer.DrawText(g, note, fSmall,
                    new Rectangle(c.X + pad, noteY, c.Width - pad * 2, S(36)), Theme.Dim, TitleWrapFlags);
            }

            void DrawMediaSearchView(Graphics g)
            {
                DrawSearchBar(g, searchRect, mediaSearchBox, "Search movies and series...", "media:clear");

                var fa = hits["mfilter:all"];
                var fm = hits["mfilter:movies"];
                var fs = hits["mfilter:series"];
                var segBg = Rectangle.Inflate(Rectangle.Union(Rectangle.Union(fa, fm), fs), S(2), S(2));
                Theme.Fill(g, segBg, Theme.CardSoft, S(8));
                DrawFilterPill(g, fa, "All", mediaFilter == MediaFilter.All, hoverKey == "mfilter:all");
                DrawFilterPill(g, fm, "Movies", mediaFilter == MediaFilter.Movies, hoverKey == "mfilter:movies");
                DrawFilterPill(g, fs, "Series", mediaFilter == MediaFilter.Series, hoverKey == "mfilter:series");

                int hintX = segBg.Right + S(12);
                var hintRect = new Rectangle(hintX, segBg.Y, Math.Max(0, Width - S(16) - hintX), segBg.Height);
                TextRenderer.DrawText(g, "Anime is in the RSS tab", fSmall, hintRect, Theme.Dim, SingleClipR);

                if (showingRecent)
                {
                    DrawRecentHeader(g);
                    DrawRecentList(g);
                    return;
                }

                g.SetClip(listArea);
                if (catalogShown.Count == 0)
                {
                    string msg = mediaLoading ? "Searching..." : (mediaStatus ?? "Search movies and series...");
                    TextRenderer.DrawText(g, msg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int rowW = listArea.Width - (contentHeight > listArea.Height ? S(10) : 0);
                    for (int i = 0; i < catalogShown.Count; i++)
                    {
                        int y = listArea.Y + rowTops[i] - sc.Value;
                        int h = rowHeights[i];
                        var row = new Rectangle(listArea.X, y, rowW, h);
                        if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom)
                            DrawCatalogRow(g, catalogShown[i], row, i == hoveredRow);
                    }
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawPosterThumb(Graphics g, string posterUrl, Rectangle pr, bool isSeries)
            {
                var bmp = f.stremio.GetCachedPoster(posterUrl);
                if (bmp != null)
                {
                    var state = g.Save();
                    using (var path = Theme.Round(pr, S(6)))
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(bmp, pr);
                    }
                    g.Restore(state);
                    Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1, pr.Height - 1), Theme.Hairline, S(6), Math.Max(1, s));
                    return;
                }

                Theme.Fill(g, pr, Theme.CardSoft, S(6));
                Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1, pr.Height - 1), Theme.Hairline, S(6), Math.Max(1, s));
                string glyph = isSeries ? "TV" : "HD";
                TextRenderer.DrawText(g, glyph, fBadge, pr, Theme.Dim, Ux.C);
            }

            void DrawCatalogRow(Graphics g, StremioCatalogItem item, Rectangle r, bool hover)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                int pw = S(46), ph = S(68);
                var posterRect = new Rectangle(r.X + S(10), r.Y + (r.Height - ph) / 2, pw, ph);
                DrawPosterThumb(g, item.PosterUrl, posterRect, item.IsSeries);

                int tx = posterRect.Right + S(14);
                int tw = Math.Max(S(100), r.Right - S(14) - tx);

                // Title
                var titleRect = new Rectangle(tx, r.Y + S(12), tw, S(20));
                TextRenderer.DrawText(g, item.Name ?? "", fTitle, titleRect, Theme.Text, SingleClipL);

                // Pills row: Type pill + Year + IMDb rating
                int bx = tx;
                int by = titleRect.Bottom + S(6);
                int bh = S(19);
                int maxRight = r.Right - S(14);

                bx = DrawBadge(g, bx, by, bh, maxRight,
                    item.IsSeries ? "Series" : "Movie",
                    item.IsSeries ? Theme.AccentSoft : Theme.CardSoft,
                    item.IsSeries ? Theme.Accent : Theme.Sub);

                if (!string.IsNullOrWhiteSpace(item.Year))
                    bx = DrawBadge(g, bx, by, bh, maxRight, item.Year, Theme.CardSoft, Theme.Sub);

                if (!string.IsNullOrWhiteSpace(item.ImdbRating))
                    bx = DrawBadge(g, bx, by, bh, maxRight, "★ " + item.ImdbRating, Color.FromArgb(28, HdrGold), HdrGold);

                // Genres subtitle
                if (item.Genres != null && item.Genres.Count > 0)
                {
                    string gText = string.Join(" · ", item.Genres.Take(4));
                    TextRenderer.DrawText(g, gText, fSmall, new Rectangle(tx, by + bh + S(5), tw, S(18)), Theme.Dim, SingleClipL);
                }
            }

            void DrawSeriesDetailView(Graphics g)
            {
                var hdr = mediaHeaderRect;
                Theme.Fill(g, hdr, Theme.Card, S(10));
                Theme.Stroke(g, new RectangleF(hdr.X + 0.5f, hdr.Y + 0.5f, hdr.Width - 1, hdr.Height - 1), Theme.Hairline, S(10), Math.Max(1, s));

                var backRect = hits["media:back"];
                DrawBackPill(g, backRect, hoverKey == "media:back", pressedKey == "media:back");

                int pw = S(36), ph = S(52);
                var posterRect = new Rectangle(backRect.Right + S(12), hdr.Y + (hdr.Height - ph) / 2, pw, ph);
                DrawPosterThumb(g, selectedMedia?.PosterUrl ?? seriesMeta?.PosterUrl, posterRect, true);

                int tx = posterRect.Right + S(12);
                int tw = Math.Max(S(80), hdr.Right - S(14) - tx);
                string title = selectedMedia?.Name ?? seriesMeta?.Name ?? "Series";
                string year = !string.IsNullOrWhiteSpace(selectedMedia?.Year) ? selectedMedia.Year : seriesMeta?.Year;
                if (!string.IsNullOrWhiteSpace(year)) title += " (" + year + ")";
                TextRenderer.DrawText(g, title, fTitle, new Rectangle(tx, hdr.Y + S(12), tw, S(22)), Theme.Text, SingleClipL);

                var genres = selectedMedia?.Genres?.Count > 0 ? selectedMedia.Genres : seriesMeta?.Genres;
                string sub = genres != null && genres.Count > 0 ? string.Join(" · ", genres.Take(4)) : "Select a season and episode";
                TextRenderer.DrawText(g, sub, fSmall, new Rectangle(tx, hdr.Y + S(36), tw, S(18)), Theme.Dim, SingleClipL);

                // Season pills
                if (seriesMeta != null && seriesMeta.Seasons.Count > 0)
                {
                    for (int i = 0; i < seriesMeta.Seasons.Count; i++)
                    {
                        string key = "season:" + i.ToString(CultureInfo.InvariantCulture);
                        if (!hits.TryGetValue(key, out var sr)) continue;
                        bool active = i == selectedSeasonIdx;
                        bool hover = hoverKey == key;
                        Theme.Fill(g, sr, active ? Theme.Accent : hover ? Theme.CardHi : Theme.Card, S(8));
                        if (!active)
                            Theme.Stroke(g, new RectangleF(sr.X + 0.5f, sr.Y + 0.5f, sr.Width - 1, sr.Height - 1), Theme.Hairline, S(8), Math.Max(1, s));
                        TextRenderer.DrawText(g, seriesMeta.Seasons[i].Label, fBold, sr, active ? Theme.Ink : Theme.Sub, Ux.C);
                    }
                }

                // Episode list
                var eps = CurrentSeasonEpisodes();
                g.SetClip(listArea);
                if (mediaLoading || eps == null || eps.Count == 0)
                {
                    string msg = mediaLoading ? "Loading episodes..." : (mediaStatus ?? "No episodes found");
                    TextRenderer.DrawText(g, msg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int rowW = listArea.Width - (contentHeight > listArea.Height ? S(10) : 0);
                    for (int i = 0; i < eps.Count; i++)
                    {
                        int y = listArea.Y + rowTops[i] - sc.Value;
                        int h = rowHeights[i];
                        var row = new Rectangle(listArea.X, y, rowW, h);
                        if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom)
                            DrawEpisodeRow(g, eps[i], row, i == hoveredRow);
                    }
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawEpisodeRow(Graphics g, StremioEpisode ep, Rectangle r, bool hover)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                int bh = S(22);
                int by = r.Y + (r.Height - bh) / 2;
                int bx = DrawBadge(g, r.X + S(12), by, bh, r.Right - S(12), ep.Badge, Theme.AccentSoft, Theme.Accent);

                int dateW = string.IsNullOrWhiteSpace(ep.Released) ? 0 : MeasureSingleWidth(ep.Released, fSmall) + S(14);
                int titleW = Math.Max(S(80), r.Right - S(14) - dateW - bx - S(4));
                TextRenderer.DrawText(g, ep.Title ?? "", fTitle, new Rectangle(bx + S(4), r.Y, titleW, r.Height), Theme.Text, SingleClipL);

                if (dateW > 0)
                    TextRenderer.DrawText(g, ep.Released, fSmall, new Rectangle(r.Right - S(14) - dateW, r.Y, dateW, r.Height), Theme.Dim, SingleClipR);
            }

            void DrawStreamsView(Graphics g)
            {
                var hdr = mediaHeaderRect;
                Theme.Fill(g, hdr, Theme.Card, S(10));
                Theme.Stroke(g, new RectangleF(hdr.X + 0.5f, hdr.Y + 0.5f, hdr.Width - 1, hdr.Height - 1), Theme.Hairline, S(10), Math.Max(1, s));

                var backRect = hits["media:back"];
                DrawBackPill(g, backRect, hoverKey == "media:back", pressedKey == "media:back");

                string countText = !mediaLoading && streamItems.Count > 0
                    ? (streamItems.Count == 1 ? "1 stream" : streamItems.Count.ToString(CultureInfo.InvariantCulture) + " streams")
                    : "";
                int countW = countText.Length > 0 ? MeasureSingleWidth(countText, fSmall) + S(16) : 0;

                int tx = backRect.Right + S(12);
                int tw = Math.Max(S(80), hdr.Right - S(14) - countW - tx);

                string mainTitle = selectedEpisode != null
                    ? (selectedMedia?.Name ?? "Series") + " · S" + selectedEpisode.Season.ToString("00", CultureInfo.InvariantCulture) + "E" + selectedEpisode.Episode.ToString("00", CultureInfo.InvariantCulture)
                    : StremioClient.FormatDisplayTitle(selectedMedia);

                if (selectedEpisode != null && !string.IsNullOrWhiteSpace(selectedEpisode.Title))
                {
                    TextRenderer.DrawText(g, mainTitle, fTitle, new Rectangle(tx, hdr.Y + S(8), tw, S(20)), Theme.Text, SingleClipL);
                    TextRenderer.DrawText(g, selectedEpisode.Title, fSmall, new Rectangle(tx, hdr.Y + S(29), tw, S(17)), Theme.Dim, SingleClipL);
                }
                else
                {
                    TextRenderer.DrawText(g, mainTitle, fTitle, new Rectangle(tx, hdr.Y, tw, hdr.Height), Theme.Text, SingleClipL);
                }

                if (countW > 0)
                    TextRenderer.DrawText(g, countText, fSmall, new Rectangle(hdr.Right - S(14) - countW, hdr.Y, countW, hdr.Height), Theme.Dim, SingleClipR);

                g.SetClip(listArea);
                if (mediaLoading || streamItems.Count == 0)
                {
                    string msg = mediaLoading ? "Finding streams..." : (mediaStatus ?? "No streams found");
                    TextRenderer.DrawText(g, msg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int rowW = listArea.Width - (contentHeight > listArea.Height ? S(10) : 0);
                    for (int i = 0; i < streamItems.Count; i++)
                    {
                        int y = listArea.Y + rowTops[i] - sc.Value;
                        int h = rowHeights[i];
                        var row = new Rectangle(listArea.X, y, rowW, h);
                        if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom)
                            DrawStreamRow(g, streamItems[i], row, rowTitleHeights[i], i == hoveredRow, i == hoveredDlRow, i == pressedDlRow);
                    }
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawStreamRow(Graphics g, StremioStream strm, Rectangle r, int titleH, bool hover, bool dlHover, bool dlPressed)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                var dlRect = RowDownloadRect(r);
                int contentRight = dlRect.X - S(10);

                int bx = r.X + S(12);
                int by = r.Y + S(10);
                int bh = S(21);

                string addonTag = !string.IsNullOrWhiteSpace(strm.AddonName) ? strm.AddonName : "";
                int addonW = addonTag.Length > 0 ? MeasureSingleWidth(addonTag, fSmall) + S(10) : 0;
                int maxRight = contentRight - addonW;

                if (!string.IsNullOrEmpty(strm.Resolution))
                {
                    bool is4k = string.Equals(strm.Resolution, "4K", StringComparison.OrdinalIgnoreCase);
                    bx = DrawBadge(g, bx, by, bh, maxRight, strm.Resolution,
                        is4k ? Theme.AccentSoft : Theme.CardSoft,
                        is4k ? Theme.Accent : Theme.Text);
                }

                if (!string.IsNullOrEmpty(strm.HdrTag))
                    bx = DrawBadge(g, bx, by, bh, maxRight, strm.HdrTag, Color.FromArgb(30, HdrGold), HdrGold);

                if (!string.IsNullOrEmpty(strm.SizeText))
                    bx = DrawBadge(g, bx, by, bh, maxRight, strm.SizeText, Theme.CardSoft, Theme.Sub);

                if (!string.IsNullOrEmpty(strm.DebridTag))
                {
                    bx = DrawBadge(g, bx, by, bh, maxRight, strm.DebridTag, Theme.AccentSoft, Theme.Accent);
                }
                else
                {
                    string seedText = strm.Seeders.ToString(CultureInfo.InvariantCulture) + (strm.Seeders == 1 ? " seed" : " seeds");
                    bx = DrawBadge(g, bx, by, bh, maxRight, seedText, Color.FromArgb(30, SeedGreen), SeedGreen);
                }

                if (addonW > 0)
                    TextRenderer.DrawText(g, addonTag, fSmall, new Rectangle(bx, by, Math.Max(0, contentRight - bx), bh), Theme.Dim, SingleClipR);

                var titleRect = new Rectangle(r.X + S(12), by + bh + S(8), Math.Max(S(60), contentRight - (r.X + S(12))), titleH);
                TextRenderer.DrawText(g, strm.CleanTitle ?? "", fBody, titleRect, Theme.Sub, TitleWrapFlags);

                DrawDownloadIconButton(g, dlRect, hover, dlHover, dlPressed);
            }

            void DrawDownloadIconButton(Graphics g, Rectangle r, bool rowHover, bool dlHover, bool dlPressed)
            {
                if (dlPressed)
                {
                    Theme.Fill(g, r, Color.FromArgb(64, Theme.Accent), S(7));
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Accent, S(7), Math.Max(1, s));
                }
                else if (dlHover)
                {
                    Theme.Fill(g, r, Theme.AccentSoft, S(7));
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Accent, S(7), Math.Max(1, s));
                }
                else if (rowHover)
                {
                    Theme.Fill(g, r, Theme.CardSoft, S(7));
                    Color subtleEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), subtleEdge, S(7), Math.Max(1, s));
                }

                Color iconColor = (dlHover || dlPressed) ? Theme.Accent : (rowHover ? Theme.Sub : Theme.Dim);
                DrawDownloadTrayIcon(g, r, iconColor, 1.0f);
            }

            void DrawDownloadTrayIcon(Graphics g, Rectangle box, Color c, float iconScale)
            {
                float u = s * iconScale;
                float cx = box.X + box.Width / 2f;
                float cy = box.Y + box.Height / 2f;
                var state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var pen = new Pen(c, Math.Max(1.3f, 1.45f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    // Vertical shaft down
                    g.DrawLine(pen, cx, cy - 5.4f * u, cx, cy + 1.8f * u);
                    // Arrowhead chevron
                    g.DrawLine(pen, cx - 3.2f * u, cy - 1.1f * u, cx, cy + 2.1f * u);
                    g.DrawLine(pen, cx + 3.2f * u, cy - 1.1f * u, cx, cy + 2.1f * u);
                    // Open bottom tray
                    g.DrawLines(pen, new[]
                    {
                        new PointF(cx - 5.6f * u, cy + 2.2f * u),
                        new PointF(cx - 5.6f * u, cy + 5.2f * u),
                        new PointF(cx + 5.6f * u, cy + 5.2f * u),
                        new PointF(cx + 5.6f * u, cy + 2.2f * u),
                    });
                }
                g.Restore(state);
            }

            int DrawBadge(Graphics g, int x, int y, int h, int maxRight, string text, Color bg, Color fg)
            {
                int tw = MeasureSingleWidth(text, fBadge);
                int w = tw + S(14);
                if (x + w > maxRight) return x;
                var rect = new Rectangle(x, y, w, h);
                Theme.Fill(g, rect, bg, S(5));
                TextRenderer.DrawText(g, text, fBadge, rect, fg, Ux.C);
                return x + w + S(6);
            }

            // --- Magnet Tab Painting ---
            void DrawMagnetTab(Graphics g)
            {
                int pad = S(16);
                int cardY = S(62);
                var card = new Rectangle(pad, cardY, Math.Max(S(240), Width - pad * 2), S(150));
                Surface.DrawElevatedCard(g, card, S(10), s);

                TextRenderer.DrawText(g, "Paste a magnet link or .torrent URL", fBody,
                    new Rectangle(card.X + S(16), card.Y + S(14), card.Width - S(32), S(22)), Theme.Sub, SingleClipL);

                var magnetSr = new RectangleF(magnetInputRect.X + 0.5f, magnetInputRect.Y + 0.5f, magnetInputRect.Width - 1, magnetInputRect.Height - 1);
                Theme.Fill(g, magnetInputRect, Theme.CardSoft, S(8));
                Theme.Stroke(g, magnetSr, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                float magnetFocusT = TextInputs.FocusAmount(magnetBox);
                if (magnetFocusT > 0.01f) Theme.DrawFocusRing(g, magnetSr, S(8), magnetFocusT, s);

                if (string.IsNullOrEmpty(magnetBox.Text) && !magnetBox.Focused)
                    TextRenderer.DrawText(g, "magnet:?xt=urn:btih:...", fBody,
                        new Rectangle(magnetInputRect.X + S(10), magnetInputRect.Y, magnetInputRect.Width - S(20), magnetInputRect.Height), Theme.Dim, SingleClipL);

                bool hasLink = !string.IsNullOrWhiteSpace(magnetBox.Text);
                DrawButton(g, hits["magnet:play"], "Play stream", true, hoverKey == "magnet:play", pressedKey == "magnet:play", hasLink);
                DrawButton(g, hits["magnet:download"], "Download & Stream", false, hoverKey == "magnet:download", pressedKey == "magnet:download", hasLink);
                DrawButton(g, hits["magnet:browse"], "Browse .torrent file...", false, hoverKey == "magnet:browse", pressedKey == "magnet:browse", true);
                if (showingRecent)
                {
                    DrawRecentHeader(g);
                    DrawRecentList(g);
                }
            }

            void DrawButton(Graphics g, Rectangle r, string text, bool primary, bool hover, bool pressed, bool enabled)
            {
                if (primary && enabled)
                {
                    Theme.FillAccent(g, r, S(8), hover ? 1f : 0f, pressed ? 1f : 0f, topHighlight: true);
                }
                else
                {
                    Color bg = !enabled ? Theme.CardSoft : pressed ? Theme.CardPress : hover ? Theme.CardHi : Theme.CardSoft;
                    Theme.Fill(g, r, bg, S(8));
                    if (enabled) Theme.DrawTopHighlight(g, r, S(8));
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                }
                TextRenderer.DrawText(g, text, fBold, r, !enabled ? Theme.Dim : primary ? Theme.Ink : Theme.Text, Ux.C);
            }

            // ---------------------------------------------------------------- Hit testing & mouse
            bool ListActive => !listArea.IsEmpty && ActiveRowCount() > 0;

            int RowAt(Point p)
            {
                if (!ListActive || !listArea.Contains(p)) return -1;
                if (contentHeight > listArea.Height && p.X >= listArea.Right - S(12)) return -1;
                int rel = p.Y - listArea.Y + sc.Value;
                for (int i = 0; i < rowTops.Count; i++)
                {
                    int top = rowTops[i];
                    if (rel < top) return -1;
                    if (rel <= top + rowHeights[i]) return i;
                }
                return -1;
            }

            string HitAt(Point p)
            {
                foreach (var kv in hits)
                    if (kv.Value.Contains(p)) return kv.Key;
                return null;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                hint.Cancel();
                if (ListActive && contentHeight > listArea.Height)
                    sc.Wheel(e.Delta, S(72));
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (ListActive && sc.MouseMove(e)) { Cursor = Cursors.Default; return; }
                string hk = HitAt(e.Location);
                int row = RowAt(e.Location);
                int dlRow = -1;
                Rectangle dlAnchor = Rectangle.Empty;
                if (row >= 0 && IsDownloadableList)
                {
                    var dlRect = RowDownloadRect(RowRectAt(row));
                    if (dlRect.Contains(e.Location))
                    {
                        dlRow = row;
                        dlAnchor = dlRect;
                    }
                }
                Cursor = hk != null || row >= 0 ? Cursors.Hand : Cursors.Default;
                bool onRemove = showingRecent && row >= 0 && RowRemoveRect(RowRectAt(row)).Contains(e.Location);
                if (hk != hoverKey || row != hoveredRow || dlRow != hoveredDlRow || onRemove != hoveredRemove)
                {
                    hoveredRemove = onRemove;
                    hoverKey = hk;
                    hoveredRow = row;
                    hoveredDlRow = dlRow;
                    Invalidate();
                }

                string wantTip = null;
                Rectangle tipAnchor = Rectangle.Empty;
                if (onRemove)
                {
                    wantTip = "Remove from history";
                    tipAnchor = RowRemoveRect(RowRectAt(row));
                }
                else if (showingRecent)
                {
                    if (row >= 0 && row < recent.Count && row < rowTruncated.Count && rowTruncated[row]) { wantTip = recent[row].Title; tipAnchor = RowRectAt(row); }
                }
                else if (dlRow >= 0)
                {
                    wantTip = "Download & stream to folder";
                    tipAnchor = dlAnchor;
                }
                else if (row >= 0 && row < rowTruncated.Count && rowTruncated[row])
                {
                    if (activeTab == StreamTab.Nyaa && row < shownItems.Count) wantTip = shownItems[row].Title;
                    else if (activeTab == StreamTab.MoviesSeries && mediaScreen == MediaScreen.Streams && row < streamItems.Count) wantTip = streamItems[row].CleanTitle;
                    tipAnchor = RowRectAt(row);
                }
                string tipKey = (dlRow >= 0 ? "dl:" + dlRow : "row:" + row) + ":" + (wantTip ?? "");
                if (tipKey != lastTipKey)
                {
                    lastTipKey = tipKey;
                    if (!string.IsNullOrEmpty(wantTip)) hint.Point(this, tipAnchor, wantTip, true);
                    else hint.Cancel();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                sc.Leave();
                hint.Cancel();
                lastTipKey = null;
                if (hoverKey != null || hoveredRow >= 0 || hoveredDlRow >= 0)
                {
                    hoverKey = null;
                    hoveredRow = -1;
                    hoveredDlRow = -1;
                    Invalidate();
                }
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                sc.CaptureLost();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                hint.Cancel();
                if (e.Button == MouseButtons.Right)
                {
                    if (IsDownloadableList)
                    {
                        int rRow = RowAt(e.Location);
                        if (rRow >= 0) OpenRowContextMenu(rRow, e.Location);
                    }
                    return;
                }
                if (e.Button != MouseButtons.Left) return;
                if (ListActive && sc.MouseDown(e)) return;
                pressedKey = HitAt(e.Location);
                if (pressedKey != null) { Invalidate(); return; }

                if (activeTab == StreamTab.Nyaa && searchRect.Contains(e.Location)) { searchBox.Focus(); return; }
                if (activeTab == StreamTab.Nyaa && !HasFeed && addonInputRect.Contains(e.Location))
                {
                    PlaceInput(rssBox, addonInputRect, S(10), S(10), true);
                    rssBox.Focus();
                    return;
                }
                if (activeTab == StreamTab.MoviesSeries && !HasAddons && addonInputRect.Contains(e.Location))
                {
                    PlaceInput(addonBox, addonInputRect, S(10), S(10), true);
                    addonBox.Focus();
                    return;
                }
                if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen == MediaScreen.Search && searchRect.Contains(e.Location)) { mediaSearchBox.Focus(); return; }
                if (activeTab == StreamTab.Magnet && magnetInputRect.Contains(e.Location)) { magnetBox.Focus(); return; }

                int row = RowAt(e.Location);
                if (row < 0) return;

                if (showingRecent)
                {
                    if (row >= recent.Count) return;
                    if (RowRemoveRect(RowRectAt(row)).Contains(e.Location)) { pressedRemoveRow = row; Invalidate(); }
                    else OpenRecent(recent[row]);
                    return;
                }

                if (IsDownloadableList && RowDownloadRect(RowRectAt(row)).Contains(e.Location))
                {
                    pressedDlRow = row;
                    Invalidate();
                    return;
                }

                if (activeTab == StreamTab.Nyaa && row < shownItems.Count)
                {
                    PickDownloadableRow(row, downloadAndSave: false);
                }
                else if (activeTab == StreamTab.MoviesSeries && HasAddons)
                {
                    if (mediaScreen == MediaScreen.Search && row < catalogShown.Count)
                    {
                        var item = catalogShown[row];
                        if (item.IsSeries) _ = OpenSeriesAsync(item);
                        else _ = OpenStreamsAsync(item, null);
                    }
                    else if (mediaScreen == MediaScreen.SeriesDetail)
                    {
                        var eps = CurrentSeasonEpisodes();
                        if (eps != null && row < eps.Count)
                            _ = OpenStreamsAsync(selectedMedia, eps[row]);
                    }
                    else if (mediaScreen == MediaScreen.Streams && row < streamItems.Count)
                    {
                        PickDownloadableRow(row, downloadAndSave: false);
                    }
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (ListActive && sc.MouseUp(e)) return;
                if (pressedRemoveRow >= 0)
                {
                    int idx = pressedRemoveRow;
                    pressedRemoveRow = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && showingRecent && idx < rowTops.Count && RowRemoveRect(RowRectAt(idx)).Contains(e.Location))
                        RemoveRecent(idx);
                    return;
                }
                if (pressedDlRow >= 0)
                {
                    int dlIdx = pressedDlRow;
                    pressedDlRow = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && IsDownloadableList && dlIdx < rowTops.Count && RowDownloadRect(RowRectAt(dlIdx)).Contains(e.Location))
                        PickDownloadableRow(dlIdx, downloadAndSave: true);
                    return;
                }
                string pk = pressedKey;
                pressedKey = null;
                if (pk == null) return;
                Invalidate();
                if (HitAt(e.Location) != pk) return;

                if (pk.StartsWith("season:", StringComparison.Ordinal))
                {
                    if (int.TryParse(pk.Substring(7), out int idx) && seriesMeta != null && idx >= 0 && idx < seriesMeta.Seasons.Count)
                    {
                        selectedSeasonIdx = idx;
                        rowsDirty = true;
                        sc.JumpTo(0);
                        DoLayout();
                        Invalidate();
                    }
                    return;
                }

                switch (pk)
                {
                    case "tab:nyaa": SetTab(StreamTab.Nyaa); break;
                    case "tab:media": SetTab(StreamTab.MoviesSeries); break;
                    case "tab:magnet": SetTab(StreamTab.Magnet); break;
                    case "search:clear": searchBox.Text = ""; searchBox.Focus(); break;
                    case "media:clear": mediaSearchBox.Text = ""; mediaSearchBox.Focus(); break;
                    case "cat:anime": if (category != NyaaCategory.AnimeEnglish) { category = NyaaCategory.AnimeEnglish; _ = RunSearchAsync(); } break;
                    case "cat:all": if (category != NyaaCategory.All) { category = NyaaCategory.All; _ = RunSearchAsync(); } break;
                    case "filter:trusted": trustedOnly = !trustedOnly; _ = RunSearchAsync(); break;
                    case "group": OpenGroupMenu(); break;
                    case "sort": OpenSortMenu(); break;
                    case "magnet:play": SubmitMagnet(false); break;
                    case "magnet:download": SubmitMagnet(true); break;
                    case "magnet:browse": BrowseTorrent(); break;
                    case "rss:save": SaveFeedFromCard(); break;
                    case "addon:add": _ = AddAddonFromCardAsync(); break;
                    case "mfilter:all": if (mediaFilter != MediaFilter.All) { mediaFilter = MediaFilter.All; ApplyMediaFilter(); DoLayout(); Invalidate(); } break;
                    case "mfilter:movies": if (mediaFilter != MediaFilter.Movies) { mediaFilter = MediaFilter.Movies; ApplyMediaFilter(); DoLayout(); Invalidate(); } break;
                    case "mfilter:series": if (mediaFilter != MediaFilter.Series) { mediaFilter = MediaFilter.Series; ApplyMediaFilter(); DoLayout(); Invalidate(); } break;
                    case "media:back": NavigateBack(); break;
                    case "recent:clear": f.history.Clear(activeTab); HistoryChanged(); break;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Motion.Cancel(this);
                    CancelPending();
                    debounce.Dispose();
                    mediaDebounce.Dispose();
                    hint.Dispose();
                    sc.Dispose();
                    fHeading?.Dispose(); fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fBadge?.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
