using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    enum StreamTab { Nyaa, MyList, MoviesSeries, Magnet, Downloads, Sources }     // new values go last: they are written and read by number
    enum MediaFilter { All, Movies, Series }
    enum MediaScreen { Search, SeriesDetail, Streams }

    // Minimal Dark/OLED stream picker: RSS search, My List (MAL/AniList), Movies & Series, Magnet / File, and Downloads.
    sealed partial class StreamForm : Form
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
        readonly DebridClient debrid = new DebridClient();
        readonly TrackerListClient trackerList;
        readonly DownloadManager downloadManager;
        readonly ThumbCache thumbCache;
        readonly FolderPosters folderPosters = new FolderPosters(Paths.FolderPosters);
        readonly View view;

        public event Action<string> StreamSelected;
        public event Action<StreamPick> StreamPickSelected;
        public event Action<SourcePlay> SourcePlaySelected;          // an episode picked on the Sources tab: the player finds the video
        public Func<SourceClient> SourceClientFactory { get; set; }   // owned by the player, so a page can finish loading after this window closes
        public Action<string> SourceNotice { get; set; }
        public Func<string, CancellationToken, Task<List<JikanCandidate>>> FolderPosterSearch { get; set; }   // AniList search for the Downloads folder posters (owned by the player)
        public FolderPosters FolderPostersForTest => folderPosters;
        public Action<AnimePickerForm> FolderPosterPickerForTest { get; set; }   // tests answer the "change poster" window instead of showing it
        public SourcesPanel SourcesForTest => view.SourcesPanelForTest;
        public NyaaClient ClientForTest => client;
        public StremioClient StremioClientForTest => stremio;
        public DebridClient DebridClientForTest => debrid;
        public TrackerListClient TrackerListForTest => trackerList;
        public float ScaleForTest => s;

        readonly StreamHistory history;
        public StreamHistory HistoryForTest => history;

        public static List<StreamTab> VisibleTabs(bool hasTrackerConnected)
        {
            return hasTrackerConnected
                ? new List<StreamTab> { StreamTab.Nyaa, StreamTab.MyList, StreamTab.MoviesSeries, StreamTab.Magnet, StreamTab.Downloads, StreamTab.Sources }
                : new List<StreamTab> { StreamTab.Nyaa, StreamTab.MoviesSeries, StreamTab.Magnet, StreamTab.Downloads, StreamTab.Sources };
        }

        public static int ActiveTabIndex(IList<StreamTab> tabs, StreamTab active)
        {
            if (tabs == null || tabs.Count == 0) return 0;
            for (int i = 0; i < tabs.Count; i++)
                if (tabs[i] == active) return i;
            return 0;
        }

        public static string TabLabel(StreamTab tab)
        {
            switch (tab)
            {
                case StreamTab.Nyaa: return "RSS";
                case StreamTab.MyList: return "My List";
                case StreamTab.MoviesSeries: return "Movies & Series";
                case StreamTab.Magnet: return "Magnet / File";
                case StreamTab.Downloads: return "Downloads";
                case StreamTab.Sources: return "Sources";
                default: return "RSS";
            }
        }

        public static string TabHitKey(StreamTab tab)
        {
            switch (tab)
            {
                case StreamTab.Nyaa: return "tab:nyaa";
                case StreamTab.MyList: return "tab:mylist";
                case StreamTab.MoviesSeries: return "tab:media";
                case StreamTab.Magnet: return "tab:magnet";
                case StreamTab.Downloads: return "tab:downloads";
                case StreamTab.Sources: return "tab:sources";
                default: return "tab:nyaa";
            }
        }

        public StreamForm(float scale, Settings settings, StreamHistory streamHistory = null,
            TrackerListClient trackerListClient = null, DownloadManager downloadManager = null,
            ThumbCache thumbCache = null, StreamTab? initialTab = null)
        {
            s = scale;
            st = settings;
            NyaaClient.ExtraTrackers = st.StreamTrackers;
            history = streamHistory ?? new StreamHistory(Paths.StreamHistory);
            trackerList = trackerListClient ?? new TrackerListClient(new TokenVault(Paths.Trackers), st.MalClientId);
            this.downloadManager = downloadManager;
            this.thumbCache = thumbCache;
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
            if (initialTab.HasValue) view.SetTab(initialTab.Value);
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
        public Rectangle PosterButtonRectForTest(string folderName) => view.PosterButtonRectForTest(folderName);
        public Point MyListPosterPointForTest(int index) => view.MyListPosterPointForTest(index);
        public StreamTab ActiveTabForTest => view.ActiveTabForTest;
        public Bitmap ViewShotForTest() { var b = new Bitmap(view.Width, view.Height); view.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); return b; }
        public void SetSearchTextForTest(string text) => view.SetSearchTextForTest(text);
        public void SetMyListSampleForTest(IList<TrackerListEntry> entries, TrackerListStatus status = TrackerListStatus.Watching) => view.SetMyListSample(entries, status);
        public List<PopupItem> PosterMenuRowsForTest(TrackerListEntry entry) => view.PosterMenuRows(entry);

        // My List -> Sources: the name to search for, in the anime title language
        public static string SourceQueryTitle(TrackerListEntry entry, string titleLanguage)
        {
            if (entry == null) return "";
            if (titleLanguage != "romaji" && !string.IsNullOrWhiteSpace(entry.TitleEnglish)) return entry.TitleEnglish.Trim();
            return entry.DisplayTitle;
        }

        public static bool ClickGoesToSources(bool hasFeed, bool hasAddons, bool hasSources) => !hasFeed && !hasAddons && hasSources;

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
                debrid.Dispose();
                trackerList.Dispose();
            }
            base.Dispose(disposing);
        }

        void PickLocalFileAndClose(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var mf = Owner as MainForm;
            Close();
            if (mf != null && !mf.IsDisposed) mf.Open(path);
            else { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } }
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

        sealed partial class View : Control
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
            readonly TextBox searchBox, listSearchBox, mediaSearchBox, rssBox, addonBox, magnetBox;
            readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 250 };
            readonly System.Windows.Forms.Timer mediaDebounce = new System.Windows.Forms.Timer { Interval = 320 };
            readonly System.Windows.Forms.Timer toastTimer = new System.Windows.Forms.Timer { Interval = 2400 };
            readonly HintWindow hint;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
            readonly SourcesPanel sourcesPanel;
            public SourcesPanel SourcesPanelForTest => sourcesPanel;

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
            string selectedSourceUrl = "";
            bool sampleMode;
            List<NyaaItem> rawItems = new List<NyaaItem>();
            List<NyaaItem> shownItems = new List<NyaaItem>();
            long totalSeeds;
            bool loading;
            string statusMessage = "Search anime releases or paste a magnet link";
            CancellationTokenSource searchCts;
            CancellationTokenSource cacheCheckCts;
            CancellationTokenSource debridResolveCts;
            HashSet<string> torboxCachedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TrackerListEntry rssContextEntry;
            bool rssNextEpFilterActive;
            bool rssContextUsingEnglish;
            bool suppressContextClear;
            Rectangle rssContextRect;

            // --- My List tab state ---
            string listProvider;
            TrackerListStatus listStatus = TrackerListStatus.Watching;
            bool listLoading, listSampleMode, listLoadedOnce;
            string listError;
            List<TrackerListEntry> listRaw = new List<TrackerListEntry>();
            List<TrackerListEntry> listShown = new List<TrackerListEntry>();
            Dictionary<TrackerListStatus, int> listCounts = TrackerListClient.CountByStatus(null);
            CancellationTokenSource listCts, listPosterCts;
            readonly HashSet<string> listPosterInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int posterCols = 4, posterCardW, posterCardH, posterImgH, posterGap;
            int hoveredPoster = -1, pressedPoster = -1;

            // --- Downloads tab state (live DownloadManager + read-only folder scan) ---
            readonly DownloadsNav dlNav = new DownloadsNav();
            bool dlScannedOnce, dlFolderExists;
            List<DownloadItem> dlActive = new List<DownloadItem>();
            List<DownloadLibraryItem> dlItems = new List<DownloadLibraryItem>();
            CancellationTokenSource dlThumbCts;
            readonly HashSet<string> dlThumbInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly HashSet<string> dlPosterInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Rectangle dlHeaderRect, dlEmptyCardRect;
            int dlActiveSectionH, dlGridCols = 3, dlCardW, dlCardH, dlThumbH, dlGap;
            int hoveredDlCard = -1, pressedDlCard = -1, pressedDlPosterBtn = -1;
            readonly List<Rectangle> dlActivePauseRects = new List<Rectangle>();
            readonly List<Rectangle> dlActiveCancelRects = new List<Rectangle>();
            int hoveredDlActPause = -1, hoveredDlActCancel = -1;

            // --- Non-blocking inline toast ---
            string inlineToastText;
            float inlineToastAlpha;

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
            List<RssFeedSource> ActiveFeeds => f.st.EffectiveRssFeeds();
            bool HasFeed => ActiveFeeds.Count > 0;
            bool HasTracker => f.trackerList != null && f.trackerList.HasAnyConnected;

            string SelectedSourceLabel
            {
                get
                {
                    if (string.IsNullOrEmpty(selectedSourceUrl)) return "All";
                    var match = ActiveFeeds.FirstOrDefault(x => string.Equals(x.Url, selectedSourceUrl, StringComparison.OrdinalIgnoreCase));
                    if (match == null) { selectedSourceUrl = ""; return "All"; }
                    return string.IsNullOrWhiteSpace(match.Name) ? RssFeedSource.DefaultNameForUrl(match.Url) : match.Name;
                }
            }
            List<StreamTab> CurrentVisibleTabs => StreamForm.VisibleTabs(HasTracker || listSampleMode);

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
                    if (!suppressContextClear && rssContextEntry != null)
                    {
                        rssContextEntry = null;
                        rssNextEpFilterActive = false;
                        rssContextUsingEnglish = false;
                    }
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

                listSearchBox = MakeInput(Theme.Card);
                listSearchBox.Visible = false;
                listSearchBox.TextChanged += (o, e) =>
                {
                    ApplyMyListFilter();
                    hoveredPoster = -1;
                    sc.JumpTo(0);
                    DoLayout();
                    Invalidate();
                };
                Controls.Add(listSearchBox);

                debounce.Tick += (o, e) => { debounce.Stop(); _ = RunSearchAsync(); };
                mediaDebounce.Tick += (o, e) => { mediaDebounce.Stop(); _ = RunMediaSearchAsync(); };
                toastTimer.Tick += (o, e) =>
                {
                    toastTimer.Stop();
                    Motion.To(this, "toast", inlineToastAlpha, 0f, 180, v =>
                    {
                        inlineToastAlpha = v;
                        if (v <= 0.01f) inlineToastText = null;
                        Invalidate();
                    }, Motion.EaseOut);
                };
                sourcesPanel = new SourcesPanel(s, f.st, () => f.SourceClientFactory?.Invoke() ?? throw new SourceException("Sources aren't available here.")) { Visible = false };
                sourcesPanel.Notice = msg => f.SourceNotice?.Invoke(msg);
                sourcesPanel.MyList = () => listRaw;
                sourcesPanel.Play += p =>
                {
                    f.SourcePlaySelected?.Invoke(p);
                    f.Close();
                };
                Controls.Add(sourcesPanel);
                listProvider = f.trackerList?.DefaultProvider ?? "mal";
                if (f.downloadManager != null)
                {
                    f.downloadManager.Changed += OnDownloadManagerChanged;
                    f.downloadManager.Completed += OnDownloadManagerCompleted;
                }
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
                listSearchBox.Font = fBody;
                mediaSearchBox.Font = fBody;
                rssBox.Font = fBody;
                addonBox.Font = fBody;
                magnetBox.Font = fBody;
                picker?.SetScale(newScale);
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
                else if (activeTab == StreamTab.MyList) { listSearchBox.Focus(); listSearchBox.SelectAll(); }
                else if (activeTab == StreamTab.Sources) sourcesPanel.FocusSearch();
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
                if (picker != null) { CloseEpisodePicker(); FocusActiveInput(); return true; }
                if (activeTab == StreamTab.Sources && sourcesPanel.HandleEscape()) return true;
                if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen != MediaScreen.Search)
                {
                    NavigateBack();
                    return true;
                }
                if (activeTab == StreamTab.Downloads && !dlNav.IsRoot)
                {
                    dlNav.GoBack();
                    RefreshDownloadsView();
                    return true;
                }
                return false;
            }

            public void SetTab(StreamTab tab)
            {
                if (tab == StreamTab.MyList && !HasTracker && !listSampleMode) tab = StreamTab.Nyaa;
                if (activeTab == tab) return;
                activeTab = tab;
                PopupMenu.CloseCurrent();
                hint.Cancel();
                hoveredRow = -1;
                hoveredDlRow = -1;
                pressedDlRow = -1;
                hoveredPoster = -1;
                pressedPoster = -1;
                hoveredDlCard = -1;
                pressedDlCard = -1;
                rowsDirty = true;
                sc.JumpTo(0);
                if (activeTab == StreamTab.MyList && !listLoadedOnce && !listSampleMode && !listLoading)
                    _ = LoadTrackerListAsync(forceRefresh: false);
                if (activeTab == StreamTab.Downloads && !dlScannedOnce)
                    EnsureDownloadsLoaded();
                DoLayout();
                FocusActiveInput();
                Invalidate();
            }

            public void SetMyListSample(IList<TrackerListEntry> entries, TrackerListStatus status)
            {
                listSampleMode = true;
                listLoadedOnce = true;
                listLoading = false;
                listError = null;
                listStatus = status;
                listRaw = entries != null ? entries.ToList() : new List<TrackerListEntry>();
                listCounts = TrackerListClient.CountByStatus(listRaw);
                ApplyMyListFilter();
                activeTab = StreamTab.MyList;
                sc.JumpTo(0);
                DoLayout();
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
                toastTimer.Stop();
                CancelCts(ref searchCts);
                CancelCts(ref cacheCheckCts);
                CancelCts(ref debridResolveCts);
                CancelCts(ref mediaCts);
                CancelCts(ref posterCts);
                CancelCts(ref listCts);
                CancelCts(ref listPosterCts);
                CancelCts(ref dlThumbCts);
                CloseEpisodePicker();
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
                if (rssContextEntry != null && rssNextEpFilterActive && rssContextEntry.NextEpisode > 0)
                    filtered = filtered.Where(i => TrackerListClient.MatchesNextEpisode(i.Title, rssContextEntry.NextEpisode));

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
                CancelCts(ref cacheCheckCts);
                torboxCachedHashes.Clear();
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

                var feeds = ActiveFeeds;
                if (feeds.Count == 0)
                {
                    loading = false;
                    rawItems.Clear();
                    shownItems.Clear();
                    totalSeeds = 0;
                    rowsDirty = true;
                    statusMessage = "No RSS feeds enabled. Add or enable one in Settings > Streaming.";
                    Invalidate();
                    return;
                }

                List<RssFeedSource> targetFeeds = feeds;
                if (!string.IsNullOrEmpty(selectedSourceUrl))
                {
                    var one = feeds.FirstOrDefault(x => string.Equals(x.Url, selectedSourceUrl, StringComparison.OrdinalIgnoreCase));
                    if (one != null) targetFeeds = new List<RssFeedSource> { one };
                    else selectedSourceUrl = "";
                }

                var cts = new CancellationTokenSource();
                searchCts = cts;
                loading = true;
                statusMessage = "Searching...";
                Invalidate();

                try
                {
                    string effectiveQuery = NyaaClient.BuildEffectiveQuery(q, groupFilter);
                    var items = await f.client.SearchManyAsync(targetFeeds, effectiveQuery, category, trustedOnly, cts.Token);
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

                    if (string.Equals(f.st.DebridProvider, "torbox", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(f.st.DebridApiKey) &&
                        rawItems.Count > 0)
                    {
                        _ = CheckTorBoxCacheAsync(rawItems.Select(x => x.InfoHash).ToList());
                    }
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

            async Task CheckTorBoxCacheAsync(List<string> hashes)
            {
                CancelCts(ref cacheCheckCts);
                var cts = new CancellationTokenSource();
                cacheCheckCts = cts;
                try
                {
                    var cached = await f.debrid.CheckTorBoxCachedAsync(f.st.DebridApiKey, hashes, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    torboxCachedHashes = cached ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (torboxCachedHashes.Count > 0) Invalidate();
                }
                catch (OperationCanceledException) { }
                catch { }
            }

            void SaveFeedFromCard()
            {
                string raw = (rssBox.Text ?? "").Trim();
                if (!RssFeedSource.IsValidUrl(raw))
                {
                    rssError = "Paste a feed URL that starts with http:// or https://.";
                    Invalidate();
                    return;
                }
                if (f.st.RssFeeds == null) f.st.RssFeeds = new List<RssFeedSource>();
                if (!f.st.RssFeeds.Any(x => string.Equals(x.Url, raw, StringComparison.OrdinalIgnoreCase)))
                {
                    f.st.RssFeeds.Add(new RssFeedSource
                    {
                        Name = RssFeedSource.DefaultNameForUrl(raw),
                        Url = raw,
                        Enabled = true,
                    });
                }
                f.st.NyaaUrl = f.st.EffectiveNyaaUrl;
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
                    var items = await f.stremio.SearchCatalogAsync(q, cts.Token, f.st.HideAnimeInMovies);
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

            // ---------------------------------------------------------------- Inline toast
            void ShowInlineToast(string text)
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                inlineToastText = text;
                toastTimer.Stop();
                Motion.To(this, "toast", inlineToastAlpha, 1f, 150, v => { inlineToastAlpha = v; Invalidate(); }, Motion.EaseOut);
                toastTimer.Start();
            }

            // ---------------------------------------------------------------- My List logic
            void ApplyMyListFilter()
            {
                listShown = TrackerListClient.FilterAndSort(listRaw, listStatus, listSearchBox.Text);
            }

            async Task LoadTrackerListAsync(bool forceRefresh)
            {
                if (f.trackerList == null || !f.trackerList.HasAnyConnected) return;
                CancelCts(ref listCts);
                CancelCts(ref listPosterCts);
                listPosterInFlight.Clear();
                if (forceRefresh) f.trackerList.ClearFailedPosters();

                if (string.IsNullOrEmpty(listProvider) ||
                    (listProvider == "mal" && !f.trackerList.HasMal) ||
                    (listProvider == "anilist" && !f.trackerList.HasAniList))
                {
                    listProvider = f.trackerList.DefaultProvider ?? "mal";
                }

                var cts = new CancellationTokenSource();
                listCts = cts;
                listLoading = true;
                listError = null;
                Invalidate();

                try
                {
                    var res = await f.trackerList.FetchListAsync(listProvider, forceRefresh, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    listLoading = false;
                    listLoadedOnce = true;
                    if (!string.IsNullOrEmpty(res.ErrorMessage))
                    {
                        listError = res.ErrorMessage;
                        listRaw.Clear();
                        listShown.Clear();
                        listCounts = TrackerListClient.CountByStatus(null);
                    }
                    else
                    {
                        listError = null;
                        listRaw = res.Entries ?? new List<TrackerListEntry>();
                        listCounts = TrackerListClient.CountByStatus(listRaw);
                        ApplyMyListFilter();
                    }
                    hoveredPoster = -1;
                    sc.JumpTo(0);
                    DoLayout();
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    listLoading = false;
                    listError = "Could not load list";
                    Invalidate();
                }
            }

            void RequestVisibleMyListPosters(int firstIdx, int lastIdx)
            {
                if (listSampleMode || listShown.Count == 0) return;
                int start = Math.Max(0, firstIdx);
                int end = Math.Min(listShown.Count - 1, lastIdx + posterCols * 2);
                for (int i = start; i <= end; i++)
                {
                    var entry = listShown[i];
                    string key = !string.IsNullOrWhiteSpace(entry.PosterUrl) ? entry.PosterUrl : entry.PosterFallbackUrl;
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    if (f.trackerList.GetCachedPoster(key) != null || f.trackerList.IsPosterFailed(key)) continue;
                    if (!listPosterInFlight.Add(key)) continue;
                    if (listPosterCts == null) listPosterCts = new CancellationTokenSource();
                    _ = LoadTrackerPosterOneAsync(entry, key, listPosterCts.Token);
                }
            }

            async Task LoadTrackerPosterOneAsync(TrackerListEntry entry, string key, CancellationToken ct)
            {
                try
                {
                    var bmp = await f.trackerList.FetchPosterAsync(entry, ct);
                    if (bmp != null && !ct.IsCancellationRequested && !IsDisposed)
                        Invalidate();
                }
                catch { }
                finally
                {
                    listPosterInFlight.Remove(key);
                }
            }

            bool HasSources => sourcesPanel.ListSources().Count > 0;

            // a click on a My List card: with only Sources set up there is nothing to choose, so it searches them
            void ClickPoster(TrackerListEntry entry, Point at)
            {
                if (ClickGoesToSources(HasFeed, HasAddons, HasSources)) SearchEntryInSources(entry);
                else OpenListChooser(entry, at);
            }

            // otherwise: which search to run for it (a themed popup, one page for the kind of search, one for the source)
            void OpenListChooser(TrackerListEntry entry, Point at)
            {
                if (entry == null) return;
                hint.Cancel();
                PopupMenu menu = null;
                menu = new PopupMenu(s, ListChooserPage(entry, rows => menu.SetItems(rows)), 10, S(230));
                menu.OpenAt(this, new Rectangle(at, new Size(1, 1)), "listchoose");
            }

            public List<PopupItem> ListChooserPage(TrackerListEntry entry, Action<List<PopupItem>> turn)
            {
                Action home = () => turn(ListChooserPage(entry, turn));
                return new List<PopupItem>
                {
                    PopupItem.Header(entry.DisplayTitle),
                    new PopupItem { Text = "Search in RSS", Click = () => SearchFromTrackerEntry(entry, false, false, forceRss: true) },
                    PopupItem.Link("Search in Sources", null, () => turn(ListSourcesPage(entry, turn, home))),
                };
            }

            List<PopupItem> ListSourcesPage(TrackerListEntry entry, Action<List<PopupItem>> turn, Action back)
            {
                var rows = new List<PopupItem> { PopupItem.Back("Search in Sources", back) };
                var list = sourcesPanel.ListSources();
                foreach (var d in list)
                {
                    var def = d;
                    rows.Add(new PopupItem { Text = def.Name, Detail = def.LangLabel, Click = () => SearchEntryInSource(entry, def) });
                }
                // nothing imported yet: the row opens the Sources tab, where the + adds one
                if (list.Count == 0) rows.Add(new PopupItem { Text = "No sources loaded", Click = () => SetTab(StreamTab.Sources) });
                return rows;
            }

            // the Sources tab, that source chosen, its search box filled with the title and run
            void SearchEntryInSource(TrackerListEntry entry, SourceDef def)
            {
                string query = entry?.DisplayTitle;
                if (string.IsNullOrWhiteSpace(query) || def == null) return;
                sourcesPanel.SearchFor(def.Id, query, MalIdOf(entry), new[] { entry.TitleRomaji, entry.TitleEnglish });     // first: the list is read without fetching its default grid
                SetTab(StreamTab.Sources);
            }

            // the same in the source already picked on the Sources tab, with the title in the chosen anime title language
            void SearchEntryInSources(TrackerListEntry entry)
            {
                string query = SourceQueryTitle(entry, f.st.AnimeTitle);
                if (string.IsNullOrWhiteSpace(query)) return;
                sourcesPanel.SearchActive(query, MalIdOf(entry), new[] { entry.TitleRomaji, entry.TitleEnglish });
                SetTab(StreamTab.Sources);
            }

            static int MalIdOf(TrackerListEntry entry) =>
                entry.MalId ?? (string.Equals(entry.Provider, "mal", StringComparison.OrdinalIgnoreCase) ? entry.Id : 0);

            void SearchFromTrackerEntry(TrackerListEntry entry, bool useEnglish, bool activateNextEp, bool forceRss = false)
            {
                if (entry == null) return;
                string query = useEnglish && entry.HasDistinctEnglishTitle ? entry.TitleEnglish.Trim() : entry.DisplayTitle;
                if (string.IsNullOrWhiteSpace(query)) return;

                if (!HasFeed && HasAddons && !forceRss)
                {
                    SearchTrackerEntryInMoviesSeries(entry);
                    return;
                }

                rssContextEntry = entry;
                rssNextEpFilterActive = activateNextEp && entry.NextEpisode > 0;
                rssContextUsingEnglish = useEnglish && entry.HasDistinctEnglishTitle;

                SetTab(StreamTab.Nyaa);
                if (!HasFeed) return;

                suppressContextClear = true;
                try { searchBox.Text = query; }
                finally { suppressContextClear = false; }
                debounce.Stop();
                _ = RunSearchAsync();
                DoLayout();
                Invalidate();
            }

            void SearchTrackerEntryInMoviesSeries(TrackerListEntry entry)
            {
                if (entry == null || !HasAddons) return;
                string query = entry.DisplayTitle;
                if (string.IsNullOrWhiteSpace(query)) return;
                mediaScreen = MediaScreen.Search;
                SetTab(StreamTab.MoviesSeries);
                mediaSearchBox.Text = query;
                mediaDebounce.Stop();
                _ = RunMediaSearchAsync();
            }

            void OpenExternalUrl(string url)
            {
                if (string.IsNullOrWhiteSpace(url)) return;
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            }

            void OpenPosterContextMenu(TrackerListEntry entry, Point clientLoc)
            {
                if (entry == null) return;
                hint.Cancel();
                new PopupMenu(s, PosterMenuRows(entry), 8, S(210)).OpenAt(this, new Rectangle(clientLoc, new Size(1, 1)), "posterctx");
            }

            public List<PopupItem> PosterMenuRows(TrackerListEntry entry)
            {
                var rows = new List<PopupItem>
                {
                    new PopupItem { Text = "Search releases", Click = () => SearchFromTrackerEntry(entry, false, false) },
                };
                if (entry.NextEpisode > 0)
                {
                    string epNum = entry.NextEpisode.ToString("00", CultureInfo.InvariantCulture);
                    rows.Add(new PopupItem
                    {
                        Text = "Search next episode (Ep " + epNum + ")",
                        Click = () => SearchFromTrackerEntry(entry, false, true),
                    });
                }
                if (entry.HasDistinctEnglishTitle)
                {
                    rows.Add(new PopupItem
                    {
                        Text = "Search English title",
                        Click = () => SearchFromTrackerEntry(entry, true, false),
                    });
                }
                if (HasAddons)
                {
                    rows.Add(new PopupItem
                    {
                        Text = "Search in Movies & Series",
                        Click = () => SearchTrackerEntryInMoviesSeries(entry),
                    });
                }
                if (HasSources)
                {
                    rows.Add(new PopupItem
                    {
                        Text = "Search in Sources",
                        Click = () => SearchEntryInSources(entry),
                    });
                }
                rows.Add(PopupItem.Line());
                string siteLabel = string.Equals(entry.Provider, "anilist", StringComparison.OrdinalIgnoreCase)
                    ? "Open on AniList"
                    : "Open on MAL";
                rows.Add(new PopupItem { Text = siteLabel, Click = () => OpenExternalUrl(entry.ExternalUrl) });
                return rows;
            }

            // ---------------------------------------------------------------- Downloads tab logic
            void OnDownloadManagerChanged()
            {
                if (IsDisposed) return;
                void Apply()
                {
                    if (IsDisposed) return;
                    dlActive = f.downloadManager != null ? f.downloadManager.GetActiveItems() : new List<DownloadItem>();
                    if (activeTab == StreamTab.Downloads)
                    {
                        DoLayout();
                        Invalidate();
                    }
                }
                if (IsHandleCreated && InvokeRequired) { try { BeginInvoke((Action)Apply); } catch { } }
                else Apply();
            }

            void OnDownloadManagerCompleted(DownloadItem completed)
            {
                if (IsDisposed) return;
                void Apply()
                {
                    if (IsDisposed) return;
                    if (activeTab == StreamTab.Downloads) RefreshDownloadsView();
                }
                if (IsHandleCreated && InvokeRequired) { try { BeginInvoke((Action)Apply); } catch { } }
                else Apply();
            }

            void EnsureDownloadsLoaded()
            {
                dlScannedOnce = true;
                RefreshDownloadsView();
            }

            void RefreshDownloadsView()
            {
                hoveredDlCard = -1;
                pressedDlCard = -1;
                hoveredDlActPause = -1;
                hoveredDlActCancel = -1;
                CancelCts(ref dlThumbCts);
                dlThumbInFlight.Clear();
                dlPosterInFlight.Clear();

                dlActive = f.downloadManager != null ? f.downloadManager.GetActiveItems() : new List<DownloadItem>();
                var scan = DownloadsLibrary.ScanWithLinkedFolders(f.st.EffectiveStreamDownloadDir, f.st.LibraryFolders, dlNav);
                dlFolderExists = scan.Exists;
                dlItems = scan.Items;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            void RequestVisibleDownloadThumbs(int firstIdx, int lastIdx)
            {
                if (f.thumbCache == null || dlItems.Count == 0) return;
                int start = Math.Max(0, firstIdx);
                int end = Math.Min(dlItems.Count - 1, lastIdx + dlGridCols);
                for (int i = start; i <= end; i++)
                {
                    var it = dlItems[i];
                    if (it.IsFolder || it.IsCloudOnly || string.IsNullOrWhiteSpace(it.FullPath)) continue;
                    if (f.thumbCache.TryCached(it.FullPath) != null) continue;
                    if (!dlThumbInFlight.Add(it.FullPath)) continue;
                    if (dlThumbCts == null) dlThumbCts = new CancellationTokenSource();
                    _ = LoadDownloadThumbOneAsync(it.FullPath, dlThumbCts.Token);
                }
            }

            // Cover art for the folders on screen (and one row past them), when the Settings toggle is on. A cloud folder is no
            // different: only its name is used, so nothing is downloaded from the drive.
            void RequestVisibleFolderPosters(int firstIdx, int lastIdx)
            {
                if (!f.st.FolderPosters || f.FolderPosterSearch == null || dlItems.Count == 0) return;
                int start = Math.Max(0, firstIdx);
                int end = Math.Min(dlItems.Count - 1, lastIdx + dlGridCols);
                for (int i = start; i <= end; i++)
                {
                    var it = dlItems[i];
                    if (!it.IsFolder || it.IsLinkedRoot || string.IsNullOrWhiteSpace(it.Name)) continue;
                    string cover = f.folderPosters.Cached(it.Name);
                    bool have = cover != null && f.trackerList.GetCachedPoster(cover, true) != null;
                    if (have || cover != null && f.trackerList.IsPosterFailed(cover) || cover == null && !f.folderPosters.NeedsLookup(it.Name)) continue;
                    if (!dlPosterInFlight.Add(it.Name)) continue;
                    if (dlThumbCts == null) dlThumbCts = new CancellationTokenSource();
                    _ = LoadFolderPosterAsync(it.Name, dlThumbCts.Token);
                }
            }

            async Task LoadFolderPosterAsync(string name, CancellationToken ct)
            {
                try
                {
                    string cover = f.folderPosters.Cached(name) ?? await f.folderPosters.CoverAsync(name, f.FolderPosterSearch, ct);
                    if (cover != null && f.trackerList.GetCachedPoster(cover, true) == null) await f.trackerList.FetchPosterAsync(cover, null, ct, true);
                    if (!ct.IsCancellationRequested && !IsDisposed) Invalidate();
                }
                catch { }
                finally { dlPosterInFlight.Remove(name); }
            }

            async Task LoadDownloadThumbOneAsync(string path, CancellationToken ct)
            {
                try
                {
                    var res = await f.thumbCache.EnsureAsync(path, 0, ct);
                    if (res.Thumb != null && !ct.IsCancellationRequested && !IsDisposed)
                        Invalidate();
                }
                catch { }
                finally
                {
                    dlThumbInFlight.Remove(path);
                }
            }

            void OpenDownloadsFolderInExplorer()
            {
                string root = f.st.EffectiveStreamDownloadDir;
                string target = dlNav.CurrentTargetDirectory(root);
                if (!Directory.Exists(target)) target = Directory.Exists(root) ? root : Path.GetDirectoryName(root);
                if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
                {
                    ShowInlineToast("Downloads folder does not exist yet");
                    return;
                }
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true }); } catch { }
            }

            // folders that can have a poster of the user's choosing (not the linked roots, which are a drive, not a show)
            bool CanChangePoster(DownloadLibraryItem it) => f.st.FolderPosters && f.FolderPosterSearch != null && it != null && it.IsFolder && !it.IsLinkedRoot;

            // the "Change poster" pill on a folder card's tile, top left
            Rectangle PosterBtnRect(Rectangle card) =>
                new Rectangle(card.X + S(12), card.Y + S(16), MeasureSingleWidth("Change poster", fBadge) + S(14), S(20));

            bool PosterBtnHit(int idx, Point p) => idx >= 0 && idx < dlItems.Count && CanChangePoster(dlItems[idx]) && PosterBtnRect(DownloadCardRect(idx)).Contains(p);

            // AniList search: the user picks which anime's poster the folder shows (a spin-off or another season, say)
            void ChangeFolderPoster(DownloadLibraryItem item)
            {
                if (!CanChangePoster(item)) return;
                hint.Cancel();
                using (var pk = new AnimePickerForm(s, new AniSkipService(Paths.AnimeFolders), f.st, item.FullPath, PickerMode.Pick,
                    "Which anime's poster should " + item.Name + " show? Seasons and spin-offs are separate entries."))
                {
                    pk.TopMost = f.TopMost;
                    if (f.FolderPosterPickerForTest != null) f.FolderPosterPickerForTest(pk); else pk.ShowDialog(f);
                    if (IsDisposed || Disposing || pk.Choice != PickerChoice.Picked || pk.Picked == null) return;
                    if (string.IsNullOrEmpty(pk.Picked.CoverUrl)) { ShowInlineToast("That anime has no poster"); return; }
                    f.folderPosters.Set(item.Name, pk.Picked.CoverUrl);
                    dlPosterInFlight.Remove(item.Name);
                    Invalidate();   // the paint asks for the new picture
                }
            }

            void OpenDownloadItem(DownloadLibraryItem item)
            {
                if (item == null) return;
                if (item.IsLinkedRoot)
                {
                    dlNav.PushLinkedRoot(item.LinkedRootPath, item.Name);
                    viewT = 0f;
                    Motion.To(this, "view", 0f, 1f, 170, v => { viewT = v; Invalidate(); }, Motion.EaseOut);
                    RefreshDownloadsView();
                    return;
                }
                if (item.IsFolder)
                {
                    dlNav.Push(item.Name);
                    viewT = 0f;
                    Motion.To(this, "view", 0f, 1f, 170, v => { viewT = v; Invalidate(); }, Motion.EaseOut);
                    RefreshDownloadsView();
                    return;
                }
                if (!string.IsNullOrWhiteSpace(item.FullPath) && File.Exists(item.FullPath))
                    f.PickLocalFileAndClose(item.FullPath);
            }

            static string PickNextUnwatchedEpisode(string folderPath)
            {
                var vids = EpisodeRename.Videos(folderPath);
                if (vids.Count == 0) return null;
                try
                {
                    var resume = new ResumeStore();
                    resume.Load(Paths.Resume);
                    for (int i = 0; i < vids.Count; i++)
                    {
                        if (!resume.IsWatched(vids[i]))
                            return vids[i];
                    }
                }
                catch { }
                return vids[0];
            }

            void OpenDownloadCardContextMenu(DownloadLibraryItem item, Point clientLoc)
            {
                if (item == null) return;
                hint.Cancel();
                var rows = new List<PopupItem>
                {
                    new PopupItem
                    {
                        Text = "Play",
                        Click = () =>
                        {
                            if (!item.IsFolder) { OpenDownloadItem(item); return; }
                            string nextEp = PickNextUnwatchedEpisode(item.FullPath);
                            if (!string.IsNullOrEmpty(nextEp)) f.PickLocalFileAndClose(nextEp);
                            else ShowInlineToast("No video files in this folder");
                        },
                    },
                    new PopupItem
                    {
                        Text = "Open file location",
                        Click = () =>
                        {
                            if (!FileActions.Exists(item.FullPath)) { FileGone(); return; }
                            try
                            {
                                Process.Start(new ProcessStartInfo("explorer.exe", FileActions.ExplorerSelectArguments(item.FullPath)) { UseShellExecute = true });
                            }
                            catch { }
                        },
                    },
                    new PopupItem
                    {
                        Text = item.IsFolder ? "Copy folder" : "Copy file",
                        Click = () =>
                        {
                            if (!FileActions.Exists(item.FullPath)) { FileGone(); return; }
                            string what = item.IsFolder ? "folder" : "file";
                            ShowInlineToast(FileActions.CopyToClipboard(item.FullPath) ? "Copied " + what : "Could not copy " + what);
                        },
                    },
                    new PopupItem
                    {
                        Text = "Rename episodes",
                        Click = () =>
                        {
                            string folder = item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath);
                            if (string.IsNullOrEmpty(folder) || EpisodeRename.Videos(folder).Count == 0)
                            {
                                ShowInlineToast("No video files to rename");
                                return;
                            }
                            using (var picker = new AnimePickerForm(s, new AniSkipService(Paths.AnimeFolders), f.st, folder, PickerMode.Rename))
                            {
                                picker.TopMost = f.TopMost;
                                picker.ShowDialog(f);
                            }
                            RefreshDownloadsView();
                        },
                    },
                    new PopupItem { Text = "Change poster", Disabled = !CanChangePoster(item), Click = () => ChangeFolderPoster(item) },
                    PopupItem.Line(),
                    item.IsLinkedRoot
                        ? new PopupItem
                        {
                            Text = "Unlink folder",
                            Click = () =>
                            {
                                if (f.st.RemoveLibraryFolder(item.LinkedRootPath))
                                {
                                    f.st.Save();
                                    RefreshDownloadsView();
                                    ShowInlineToast("Folder unlinked");
                                }
                            },
                        }
                        : new PopupItem
                        {
                            Text = "Delete",
                            Click = () =>
                            {
                                string msg = item.IsFolder
                                    ? "Move folder \"" + item.Name + "\" to the Recycle Bin?"
                                    : "Move \"" + item.Name + "\" to the Recycle Bin?";
                                if (BlendDialog.Show(f, msg, "Delete download", MessageBoxButtons.YesNo, s) != DialogResult.Yes)
                                    return;
                                if (DownloadsLibrary.MoveToRecycleBin(item.FullPath))
                                    RefreshDownloadsView();
                                else
                                    ShowInlineToast("Could not move item to Recycle Bin");
                            },
                        },
                };
                new PopupMenu(s, rows, 7, S(186)).OpenAt(this, new Rectangle(clientLoc, new Size(1, 1)), "dlctx");
            }

            // moved or deleted outside Blend since the grid was drawn
            void FileGone()
            {
                RefreshDownloadsView();
                ShowInlineToast("File not found");
            }

            // ---------------------------------------------------------------- Magnet & RSS menus
            void SubmitMagnet(bool downloadAndSave = false)
            {
                string link = (magnetBox.Text ?? "").Trim();
                if (link.Length == 0) return;
                RecordLink(link);
                bool isDirectHttp = (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     link.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                                    !TorrEngine.IsTorrentUrl(link);
                if (downloadAndSave && !isDirectHttp && CanListEpisodes(link) && IsTorrentLink(link))
                {
                    OpenEpisodePicker(link, null, false, () => SubmitLink(link, true, false));
                    return;
                }
                SubmitLink(link, downloadAndSave, isDirectHttp);
            }

            void SubmitLink(string link, bool downloadAndSave, bool isDirectHttp)
            {
                var mode = downloadAndSave ? DownloadMode.StreamAndDownload : DownloadMode.StreamOnly;
                if (!isDirectHttp && f.st.HasDebrid && (TorrEngine.IsMagnet(link) || TorrEngine.IsTorrentFile(link)))
                {
                    _ = ResolveViaDebridAsync(link, null, mode, magnetInputRect);
                    return;
                }
                if (!downloadAndSave)
                {
                    f.PickAndClose(link);
                    return;
                }
                f.PickStreamAndClose(new StreamPick
                {
                    Url = link,
                    IsDirectHttp = isDirectHttp,
                    DownloadAndSave = true,
                    Mode = DownloadMode.StreamAndDownload,
                });
            }

            async Task ResolveViaDebridAsync(string magnetOrPath, string fallbackTitle, DownloadMode mode, Rectangle anchorRect)
            {
                CancelCts(ref debridResolveCts);
                var cts = new CancellationTokenSource();
                debridResolveCts = cts;
                var ct = cts.Token;

                string provName = DebridClient.ProviderDisplayName(f.st.DebridProvider);
                ShowInlineToast("Resolving via " + provName + "...");

                var res = await f.debrid.ResolveTorrentAsync(f.st.DebridProvider, f.st.DebridApiKey, magnetOrPath, ct);
                if (ct.IsCancellationRequested || IsDisposed) return;

                if (!res.IsOk || res.Value == null)
                {
                    string msg = !string.IsNullOrWhiteSpace(res.Message) ? res.Message : (provName + " could not resolve this torrent");
                    ShowInlineToast(msg + (activeTab == StreamTab.Nyaa ? " (right-click for P2P)" : ""));
                    return;
                }

                var torrent = res.Value;
                string packFolder = torrent.VideoFiles.Count > 1 ? (!string.IsNullOrWhiteSpace(torrent.Title) ? torrent.Title : fallbackTitle) : null;
                if (torrent.VideoFiles.Count == 1)
                {
                    await ResolveAndPlayDebridFileAsync(torrent, torrent.VideoFiles[0], fallbackTitle, mode, packFolder, ct);
                    return;
                }
                if (mode != DownloadMode.StreamOnly && f.TorrentLister != null)
                {
                    OpenEpisodePicker(magnetOrPath, fallbackTitle, false, null);     // a pack: let them choose what to save
                    return;
                }

                var anchor = anchorRect.IsEmpty
                    ? new Rectangle(Width / 2 - S(150), Height / 2 - S(10), S(300), S(20))
                    : anchorRect;
                var rows = torrent.VideoFiles.Select(file =>
                {
                    string sz = DebridClient.FormatFileSize(file.SizeBytes);
                    string lbl = string.IsNullOrEmpty(sz) ? file.FileName : file.FileName + " · " + sz;
                    return new PopupItem
                    {
                        Text = lbl,
                        Click = () => { _ = ResolveAndPlayDebridFileAsync(torrent, file, file.FileName, mode, packFolder, CancellationToken.None); },
                    };
                }).ToList();
                new PopupMenu(s, rows, 12, Math.Min(Width - S(40), S(460))).OpenAt(this, anchor, "debridfiles");
            }

            async Task ResolveAndPlayDebridFileAsync(DebridTorrent torrent, DebridFile file, string fallbackTitle, DownloadMode mode, string packFolder, CancellationToken ct)
            {
                ShowInlineToast("Getting direct stream link...");
                var linkRes = await f.debrid.ResolveFileLinkAsync(f.st.DebridProvider, f.st.DebridApiKey, torrent, file, ct);
                if (ct.IsCancellationRequested || IsDisposed) return;
                if (!linkRes.IsOk || string.IsNullOrWhiteSpace(linkRes.Value))
                {
                    ShowInlineToast(!string.IsNullOrWhiteSpace(linkRes.Message) ? linkRes.Message : "Could not get direct link");
                    return;
                }

                string title = !string.IsNullOrWhiteSpace(file.FileName) ? file.FileName : fallbackTitle;
                f.PickStreamAndClose(new StreamPick
                {
                    Url = linkRes.Value,
                    IsDirectHttp = true,
                    DisplayTitle = title,
                    SuggestedFileName = title,
                    KnownSizeBytes = file.SizeBytes,
                    DownloadAndSave = mode == DownloadMode.StreamAndDownload,
                    Mode = mode,
                    PackFolderName = packFolder,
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

            void PickDownloadableRow(int row, DownloadMode mode, bool forceP2p = false)
            {
                if (activeTab == StreamTab.Nyaa && row >= 0 && row < shownItems.Count)
                {
                    var item = shownItems[row];
                    string link = !string.IsNullOrEmpty(item.MagnetUri) ? item.MagnetUri : item.TorrentUrl;
                    if (string.IsNullOrWhiteSpace(link)) return;
                    RecordRelease(item, link);
                    var rowAnchor = row >= 0 && row < rowTops.Count ? RowRectAt(row) : Rectangle.Empty;
                    if (mode != DownloadMode.StreamOnly && CanListEpisodes(link) && !BatchPlan.LooksLikeSingleEpisode(item.Title))
                    {
                        OpenEpisodePicker(link, item.Title, forceP2p, () => PickRelease(item, link, mode, forceP2p, rowAnchor));
                        return;
                    }
                    PickRelease(item, link, mode, forceP2p, rowAnchor);
                }
                else if (activeTab == StreamTab.MoviesSeries && HasAddons && mediaScreen == MediaScreen.Streams && row >= 0 && row < streamItems.Count)
                {
                    var strm = streamItems[row];
                    RecordMedia(strm);
                    string display = StremioClient.FormatDisplayTitle(selectedMedia, selectedEpisode);
                    string cleanTitle = !string.IsNullOrWhiteSpace(display) ? display : strm.CleanTitle;
                    f.PickStreamAndClose(new StreamPick
                    {
                        IsDirectHttp = strm.IsDirect,
                        Url = strm.IsDirect ? strm.Url : strm.MagnetUri,
                        PreferredFileId = strm.IsDirect ? (int?)null : strm.PreferredTorrFileId,
                        DisplayTitle = display,
                        CleanName = true,
                        Media = selectedMedia == null ? null : new StreamMediaId { ImdbId = selectedMedia.ImdbId, IsSeries = selectedMedia.IsSeries, Season = selectedEpisode?.Season, Episode = selectedEpisode?.Episode },
                        // a link already says what the file is; a torrent file is only known once it is resolved
                        SuggestedFileName = strm.IsDirect ? MediaNaming.FileName(cleanTitle, null, strm.Url) : cleanTitle,
                        KnownSizeBytes = strm.SizeBytes,
                        DownloadAndSave = mode == DownloadMode.StreamAndDownload,
                        Mode = mode,
                        PackFolderName = selectedMedia != null && selectedMedia.IsSeries ? MediaNaming.Folder(selectedMedia.Name) : null,
                    });
                }
            }

            void PickRelease(NyaaItem item, string link, DownloadMode mode, bool forceP2p, Rectangle anchor)
            {
                if (!forceP2p && f.st.HasDebrid && TorrEngine.IsMagnet(link))
                {
                    _ = ResolveViaDebridAsync(link, item.Title, mode, anchor);
                    return;
                }
                if (mode == DownloadMode.StreamOnly && !forceP2p)
                {
                    f.PickAndClose(link);
                    return;
                }
                f.PickStreamAndClose(new StreamPick
                {
                    Url = link,
                    IsDirectHttp = false,
                    DisplayTitle = mode == DownloadMode.DownloadOnly ? item.Title : null,
                    SuggestedFileName = item.Title,
                    KnownSizeBytes = item.SizeBytes,
                    DownloadAndSave = mode == DownloadMode.StreamAndDownload,
                    Mode = mode,
                    ForceP2P = forceP2p,
                });
            }

            void SelectEpisodes(int row)
            {
                if (row < 0 || row >= shownItems.Count) return;
                var item = shownItems[row];
                string link = !string.IsNullOrEmpty(item.MagnetUri) ? item.MagnetUri : item.TorrentUrl;
                if (string.IsNullOrWhiteSpace(link)) return;
                RecordRelease(item, link);
                OpenEpisodePicker(link, item.Title, false, null);
            }

            void OpenRowContextMenu(int row, Point clientLoc, Rectangle? anchorRect = null)
            {
                hint.Cancel();
                var anchor = anchorRect ?? new Rectangle(clientLoc, new Size(1, 1));
                if (activeTab == StreamTab.Nyaa)
                {
                    var rows = new List<PopupItem>
                    {
                        new PopupItem { Text = f.st.HasDebrid ? "Stream via " + DebridClient.ProviderDisplayName(f.st.DebridProvider) : "Stream", Click = () => PickDownloadableRow(row, DownloadMode.StreamOnly) },
                    };
                    if (f.st.HasDebrid)
                        rows.Add(new PopupItem { Text = "Stream via P2P", Click = () => PickDownloadableRow(row, DownloadMode.StreamOnly, forceP2p: true) });
                    rows.Add(new PopupItem { Text = "Stream & download", Click = () => PickDownloadableRow(row, DownloadMode.StreamAndDownload) });
                    rows.Add(new PopupItem { Text = "Download", Click = () => PickDownloadableRow(row, DownloadMode.DownloadOnly) });
                    if (f.TorrentLister != null)
                        rows.Add(new PopupItem { Text = "Select episodes...", Click = () => SelectEpisodes(row) });
                    new PopupMenu(s, rows, 6, S(196)).OpenAt(this, anchor, "rowctx");
                    return;
                }
                var mediaRows = new List<PopupItem>
                {
                    new PopupItem { Text = "Stream", Click = () => PickDownloadableRow(row, DownloadMode.StreamOnly) },
                    new PopupItem { Text = "Stream & download", Click = () => PickDownloadableRow(row, DownloadMode.StreamAndDownload) },
                    new PopupItem { Text = "Download", Click = () => PickDownloadableRow(row, DownloadMode.DownloadOnly) },
                };
                new PopupMenu(s, mediaRows, 4, S(186)).OpenAt(this, anchor, "rowctx");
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
                        if (f.st.HasDebrid)
                            _ = ResolveViaDebridAsync(d.FileName, Path.GetFileNameWithoutExtension(d.FileName), DownloadMode.StreamOnly, magnetInputRect);
                        else
                            f.PickAndClose(d.FileName);
                    }
                }
            }

            void OpenSourceMenu()
            {
                if (!hits.TryGetValue("source", out var r) || PopupMenu.ShouldSwallowTrigger(this, "source")) return;
                var feeds = ActiveFeeds;
                var rows = new List<PopupItem>
                {
                    new PopupItem
                    {
                        Text = "All",
                        Selected = string.IsNullOrEmpty(selectedSourceUrl),
                        Click = () =>
                        {
                            if (string.IsNullOrEmpty(selectedSourceUrl)) return;
                            selectedSourceUrl = "";
                            if (!sampleMode && !string.IsNullOrWhiteSpace(searchBox.Text)) _ = RunSearchAsync();
                            else { DoLayout(); Invalidate(); }
                        },
                    },
                };
                foreach (var feed in feeds)
                {
                    string feedUrl = feed.Url;
                    string feedName = string.IsNullOrWhiteSpace(feed.Name) ? RssFeedSource.DefaultNameForUrl(feed.Url) : feed.Name;
                    rows.Add(new PopupItem
                    {
                        Text = feedName,
                        Selected = string.Equals(selectedSourceUrl, feedUrl, StringComparison.OrdinalIgnoreCase),
                        Click = () =>
                        {
                            if (string.Equals(selectedSourceUrl, feedUrl, StringComparison.OrdinalIgnoreCase)) return;
                            selectedSourceUrl = feedUrl;
                            if (!sampleMode && !string.IsNullOrWhiteSpace(searchBox.Text)) _ = RunSearchAsync();
                            else { DoLayout(); Invalidate(); }
                        },
                    });
                }
                new PopupMenu(s, rows, 8, Math.Max(S(140), r.Width)).OpenAt(this, r, "source");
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
                else if (activeTab == StreamTab.Magnet) eligible = true;
                else eligible = false;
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

            public StreamTab ActiveTabForTest => activeTab;

            // the middle of the My List card at this index
            public Point MyListPosterPointForTest(int index)
            {
                DoLayout();
                int row = index / Math.Max(1, posterCols), col = index % Math.Max(1, posterCols);
                return new Point(listArea.X + col * (posterCardW + posterGap) + posterCardW / 2, listArea.Y + row * (posterCardH + posterGap) + posterCardH / 2 - sc.Value);
            }

            // where the "Change poster" pill is on the named folder's card; empty when it has none
            public Rectangle PosterButtonRectForTest(string folderName)
            {
                DoLayout();
                int i = dlItems.FindIndex(it => it.Name == folderName);
                return i >= 0 && CanChangePoster(dlItems[i]) ? PosterBtnRect(DownloadCardRect(i)) : Rectangle.Empty;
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
                else if (activeTab == StreamTab.MyList) { listSearchBox.Text = text; }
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
                    MixedText.Draw(g, e.Title ?? "", fBody, new Rectangle(bx + S(2), r.Y, Math.Max(0, right - ageW - bx - S(2)), r.Height), Theme.Text);
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(right - ageW, r.Y, ageW, r.Height), Theme.Dim, SingleClipR);
                }
                else if (e.Tab == StreamTab.MoviesSeries)
                {
                    var poster = new Rectangle(r.X + S(10), r.Y + (r.Height - S(68)) / 2, S(46), S(68));
                    DrawPosterThumb(g, e.PosterUrl, poster, e.IsSeries);
                    int tx = poster.Right + S(14);
                    var title = new Rectangle(tx, r.Y + S(16), Math.Max(S(60), right - tx), S(22));
                    MixedText.Draw(g, e.Title ?? "", fTitle, title, Theme.Text);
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
                StreamUi.PlaceInput(box, host, leftPad, rightPad, s);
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
                int fullW = Math.Max(S(240), Width - pad * 2);

                // Top segmented tabs: 4-tab or 5-tab layout depending on whether MAL/AniList is connected
                var visTabs = CurrentVisibleTabs;
                if (!visTabs.Contains(activeTab)) activeTab = StreamTab.Nyaa;

                int tabGap = S(4);
                int idealPad = S(22);
                var tabWidths = new int[visTabs.Count];
                int sumW = 0;
                for (int i = 0; i < visTabs.Count; i++)
                {
                    int minW = visTabs[i] == StreamTab.Nyaa ? S(64) : S(78);
                    tabWidths[i] = Math.Max(minW, MeasureSingleWidth(StreamForm.TabLabel(visTabs[i]), fBold) + idealPad);
                    sumW += tabWidths[i];
                }
                int maxTabsW = fullW - S(6) - (visTabs.Count - 1) * tabGap;
                if (sumW > maxTabsW && visTabs.Count > 0)
                {
                    int trim = (sumW - maxTabsW + visTabs.Count - 1) / visTabs.Count;
                    for (int i = 0; i < visTabs.Count; i++)
                    {
                        int textW = MeasureSingleWidth(StreamForm.TabLabel(visTabs[i]), fBold) + S(10);
                        tabWidths[i] = Math.Max(textW, tabWidths[i] - trim);
                    }
                }
                int tx = pad + S(3);
                for (int i = 0; i < visTabs.Count; i++)
                {
                    hits[StreamForm.TabHitKey(visTabs[i])] = new Rectangle(tx, topY + S(3), tabWidths[i], tabBarH - S(6));
                    tx += tabWidths[i] + tabGap;
                }

                int contentTop = topY + tabBarH + S(12);

                summaryRect = Rectangle.Empty;
                searchRect = Rectangle.Empty;
                clearRect = Rectangle.Empty;
                magnetInputRect = Rectangle.Empty;
                addonCardRect = Rectangle.Empty;
                addonInputRect = Rectangle.Empty;
                mediaHeaderRect = Rectangle.Empty;
                recentHeaderRect = Rectangle.Empty;
                rssContextRect = Rectangle.Empty;
                dlHeaderRect = Rectangle.Empty;
                dlEmptyCardRect = Rectangle.Empty;
                dlActivePauseRects.Clear();
                dlActiveCancelRects.Clear();
                RefreshRecent();

                if (activeTab != StreamTab.Nyaa || HasFeed) rssBox.Visible = false;
                if (activeTab != StreamTab.MyList) listSearchBox.Visible = false;
                if (activeTab != StreamTab.Sources) sourcesPanel.Visible = false;

                if (activeTab == StreamTab.Sources)
                {
                    // the panel is a child window of its own: it draws and handles the mouse below the tabs
                    searchBox.Visible = false;
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;
                    magnetBox.Visible = false;
                    listArea = Rectangle.Empty;
                    contentHeight = 0;
                    var panelRect = new Rectangle(0, contentTop, Width, Math.Max(S(100), Height - contentTop));      // starts where My List's search bar does
                    if (sourcesPanel.Bounds != panelRect) sourcesPanel.Bounds = panelRect;
                    if (!sourcesPanel.Visible) { sourcesPanel.Visible = true; sourcesPanel.Activate(); }
                }
                else if (activeTab == StreamTab.Nyaa && !HasFeed)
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

                    int leftLimit = cx + S(88);
                    int groupW = MeasureDropPillWidth("Group: " + groupFilter, 108);
                    int groupX = Math.Max(leftLimit, sortX - S(8) - groupW);
                    groupW = Math.Max(S(78), sortX - S(8) - groupX);
                    hits["group"] = new Rectangle(groupX, filterY, groupW, filterH);

                    if (ActiveFeeds.Count >= 2)
                    {
                        int srcMaxRight = groupX - S(8);
                        int availSrc = srcMaxRight - leftLimit;
                        if (availSrc >= S(64))
                        {
                            int srcW = Math.Min(availSrc, MeasureDropPillWidth(SelectedSourceLabel, 76));
                            hits["source"] = new Rectangle(srcMaxRight - srcW, filterY, srcW, filterH);
                        }
                    }

                    int belowFilterY = filterY + filterH + S(8);
                    if (rssContextEntry != null && !showingRecent)
                    {
                        rssContextRect = new Rectangle(pad, belowFilterY, fullW, S(34));
                        int rx = rssContextRect.Right - S(8);
                        int closeSz = S(22);
                        var closeR = new Rectangle(rx - closeSz, rssContextRect.Y + (rssContextRect.Height - closeSz) / 2, closeSz, closeSz);
                        hits["ctx:close"] = closeR;
                        rx = closeR.X - S(8);

                        if (rssContextEntry.HasDistinctEnglishTitle)
                        {
                            string langLbl = rssContextUsingEnglish ? "Try Romaji title" : "Try English title";
                            int lw = MeasureSingleWidth(langLbl, fSmall) + S(20);
                            var langR = new Rectangle(rx - lw, rssContextRect.Y + S(5), lw, S(24));
                            hits["ctx:lang"] = langR;
                            rx = langR.X - S(6);
                        }
                        if (rssContextEntry.NextEpisode > 0)
                        {
                            string epLbl = "Next: Ep " + rssContextEntry.NextEpisode.ToString("00", CultureInfo.InvariantCulture);
                            int ew = MeasureSingleWidth(epLbl, fSmall) + S(20);
                            var epR = new Rectangle(rx - ew, rssContextRect.Y + S(5), ew, S(24));
                            hits["ctx:nextep"] = epR;
                        }
                        belowFilterY = rssContextRect.Bottom + S(6);
                    }

                    int summaryTop = belowFilterY;
                    int summaryH = !showingRecent && shownItems.Count > 0 && !loading ? S(18) : 0;
                    summaryRect = summaryH > 0
                        ? new Rectangle(pad + S(2), summaryTop, Math.Max(S(200), fullW - S(4)), summaryH)
                        : Rectangle.Empty;

                    int listTop = summaryH > 0 ? summaryRect.Bottom + S(6) : belowFilterY + S(4);
                    if (showingRecent) listTop = LayoutRecentHeader(pad, filterY + filterH + S(8), fullW);
                    listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));
                    RebuildRowMetrics();
                }
                else if (activeTab == StreamTab.MyList)
                {
                    searchBox.Visible = false;
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;
                    magnetBox.Visible = false;

                    searchRect = new Rectangle(pad, contentTop, fullW, S(36));
                    clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
                    if (!string.IsNullOrEmpty(listSearchBox.Text)) hits["mylist:clear"] = clearRect;
                    PlaceInput(listSearchBox, searchRect, S(32), S(34), true);

                    int filterY = searchRect.Bottom + S(10);
                    int filterH = S(28);

                    // Right side: Refresh icon button + optional MAL / AniList switcher
                    int rightX = Width - pad;
                    int refSz = filterH;
                    var refR = new Rectangle(rightX - refSz, filterY, refSz, refSz);
                    hits["mylist:refresh"] = refR;
                    rightX = refR.X - S(8);

                    if (f.trackerList != null && f.trackerList.HasMal && f.trackerList.HasAniList)
                    {
                        int alW = MeasureSingleWidth("AniList", fSmall) + S(16);
                        int malW = MeasureSingleWidth("MAL", fSmall) + S(16);
                        var alR = new Rectangle(rightX - alW, filterY, alW, filterH);
                        var malR = new Rectangle(alR.X - S(2) - malW, filterY, malW, filterH);
                        hits["mylist:prov:anilist"] = alR;
                        hits["mylist:prov:mal"] = malR;
                        rightX = malR.X - S(10);
                    }

                    // Left side: 5 status pills with counts
                    var statuses = new[]
                    {
                        TrackerListStatus.Watching,
                        TrackerListStatus.PlanToWatch,
                        TrackerListStatus.OnHold,
                        TrackerListStatus.Completed,
                        TrackerListStatus.Dropped,
                    };
                    int sx = pad;
                    int sy = filterY;
                    for (int i = 0; i < statuses.Length; i++)
                    {
                        var stVal = statuses[i];
                        int cnt = listCounts != null && listCounts.TryGetValue(stVal, out int c) ? c : 0;
                        string lbl = TrackerListClient.StatusLabel(stVal) + " " + cnt.ToString(CultureInfo.InvariantCulture);
                        int pw = MeasureSingleWidth(lbl, fSmall) + S(16);
                        int rowLimit = sy == filterY ? rightX : Width - pad;
                        if (sx + pw > rowLimit && sx > pad)
                        {
                            sx = pad;
                            sy += filterH + S(6);
                        }
                        hits["mylist:status:" + ((int)stVal).ToString(CultureInfo.InvariantCulture)] = new Rectangle(sx, sy, pw, filterH);
                        sx += pw + S(6);
                    }

                    int listTop = sy + filterH + S(12);
                    listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));

                    // Responsive 2:3 poster grid metrics (3 to 5 columns, ~4 at default width)
                    var grid = StreamUi.MeasureGrid(listArea.Width, s, titleLineH);
                    posterGap = grid.Gap;
                    posterCols = grid.Cols;
                    posterCardW = grid.CardW;
                    posterImgH = grid.ImgH;
                    posterCardH = grid.CardH;

                    if (!string.IsNullOrEmpty(listError) && !listLoading)
                    {
                        contentHeight = 0;
                        int btnW = S(96), btnH = S(32);
                        hits["mylist:retry"] = new Rectangle(
                            listArea.X + (listArea.Width - btnW) / 2,
                            listArea.Y + listArea.Height / 2 + S(14),
                            btnW, btnH);
                    }
                    else
                    {
                        int rows = (listShown.Count + posterCols - 1) / posterCols;
                        contentHeight = rows > 0 ? rows * (posterCardH + posterGap) - posterGap + S(8) : 0;
                    }
                }
                else if (activeTab == StreamTab.Downloads)
                {
                    searchBox.Visible = false;
                    mediaSearchBox.Visible = false;
                    addonBox.Visible = false;
                    magnetBox.Visible = false;
                    if (!dlScannedOnce) EnsureDownloadsLoaded();

                    dlHeaderRect = new Rectangle(pad, contentTop, fullW, S(34));

                    // Right side of header: Open folder icon button
                    int rx = dlHeaderRect.Right;
                    int openSz = S(30);
                    var openR = new Rectangle(rx - openSz, dlHeaderRect.Y + S(2), openSz, openSz);
                    hits["dl:openfolder"] = openR;
                    rx = openR.X - S(10);

                    // Left side of header: Breadcrumb bar
                    int bx = dlHeaderRect.X;
                    if (!dlNav.IsRoot)
                    {
                        var backR = new Rectangle(bx, dlHeaderRect.Y + S(3), S(28), S(28));
                        hits["dl:back"] = backR;
                        bx = backR.Right + S(6);
                    }
                    var crumbs = dlNav.BreadcrumbLabels();
                    for (int i = 0; i < crumbs.Count; i++)
                    {
                        int cw = Math.Min(Math.Max(S(48), rx - bx), MeasureSingleWidth(crumbs[i], i == crumbs.Count - 1 ? fBold : fBody) + S(12));
                        if (bx + cw > rx && i > 0) break;
                        hits["dl:crumb:" + (i - 1).ToString(CultureInfo.InvariantCulture)] = new Rectangle(bx, dlHeaderRect.Y + S(3), cw, S(28));
                        bx += cw + S(14);
                    }

                    int listTop = dlHeaderRect.Bottom + S(10);
                    listArea = new Rectangle(pad, listTop, fullW, Math.Max(S(100), Height - listTop - pad));

                    bool hasActive = dlNav.IsRoot && dlActive.Count > 0;
                    if (!hasActive && dlItems.Count == 0)
                    {
                        int cw = Math.Min(S(380), fullW);
                        int ch = S(168);
                        dlEmptyCardRect = new Rectangle(
                            listArea.X + (listArea.Width - cw) / 2,
                            listArea.Y + Math.Max(S(16), (listArea.Height - ch) / 2 - S(12)),
                            cw, ch);
                        int btnW = S(128), btnH = S(34);
                        hits["dl:emptyopen"] = new Rectangle(
                            dlEmptyCardRect.X + (dlEmptyCardRect.Width - btnW) / 2,
                            dlEmptyCardRect.Bottom - S(22) - btnH,
                            btnW, btnH);
                        dlActiveSectionH = 0;
                        contentHeight = 0;
                    }
                    else
                    {
                        dlGap = S(12);
                        int availW = Math.Max(S(240), listArea.Width - S(12));
                        int y = 0;
                        if (hasActive)
                        {
                            y += S(22); // "Active downloads" heading
                            int cardH = S(64);
                            for (int i = 0; i < dlActive.Count; i++)
                            {
                                var cardR = new Rectangle(listArea.X, listArea.Y + y - sc.Value, availW, cardH);
                                int iconSz = S(28);
                                var cancelR = new Rectangle(cardR.Right - S(10) - iconSz, cardR.Y + (cardH - iconSz) / 2, iconSz, iconSz);
                                var pauseR = new Rectangle(cancelR.X - S(6) - iconSz, cardR.Y + (cardH - iconSz) / 2, iconSz, iconSz);
                                dlActivePauseRects.Add(pauseR);
                                dlActiveCancelRects.Add(cancelR);
                                y += cardH + S(8);
                            }
                            y += S(8);
                            dlActiveSectionH = y;
                            if (dlItems.Count > 0) y += S(24); // "Library" heading
                        }
                        else
                        {
                            dlActiveSectionH = 0;
                        }

                        int targetW = S(210);
                        dlGridCols = Math.Max(2, Math.Min(4, (availW + dlGap) / Math.Max(1, targetW + dlGap)));
                        dlCardW = Math.Max(S(140), (availW - (dlGridCols - 1) * dlGap) / dlGridCols);
                        dlThumbH = (int)Math.Round(Math.Max(S(60), dlCardW - S(12)) * 9f / 16f);
                        dlCardH = S(6) + dlThumbH + S(8) + titleLineH + S(3) + S(16) + S(8);

                        int rows = (dlItems.Count + dlGridCols - 1) / dlGridCols;
                        contentHeight = rows > 0 ? y + rows * (dlCardH + dlGap) - dlGap + S(8) : y;
                    }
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
                else if (activeTab == StreamTab.MyList) DrawMyListTab(g);
                else if (activeTab == StreamTab.MoviesSeries) DrawMoviesSeriesTab(g);
                else if (activeTab == StreamTab.Downloads) DrawDownloadsTab(g);
                else if (activeTab == StreamTab.Sources) { }      // its panel paints itself
                else DrawMagnetTab(g);
                StartRecentPosters();
                if (slideY > 0.1f) g.ResetTransform();
                if (viewT < 0.999f)
                {
                    var vis = CurrentVisibleTabs;
                    int fadeTop = hits.TryGetValue(StreamForm.TabHitKey(vis[0]), out var firstTab) ? firstTab.Bottom + S(8) : S(52);
                    using (var fade = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1f - viewT)), Theme.Bg)))
                        g.FillRectangle(fade, 0, fadeTop, Width, Math.Max(0, Height - fadeTop));
                }
                DrawInlineToast(g);
            }

            void DrawTopTabs(Graphics g)
            {
                var vis = CurrentVisibleTabs;
                if (vis.Count == 0) return;

                Rectangle union = Rectangle.Empty;
                for (int i = 0; i < vis.Count; i++)
                {
                    if (!hits.TryGetValue(StreamForm.TabHitKey(vis[i]), out var r)) continue;
                    union = union.IsEmpty ? r : Rectangle.Union(union, r);
                }
                if (union.IsEmpty) return;

                var tabsBg = Rectangle.Inflate(union, S(3), S(3));
                Surface.DrawRecessedField(g, tabsBg, S(9), s);

                for (int i = 0; i < vis.Count; i++)
                {
                    string key = StreamForm.TabHitKey(vis[i]);
                    if (hoverKey == key && activeTab != vis[i] && hits.TryGetValue(key, out var hr))
                        Theme.Fill(g, hr, Theme.CardHi, S(7));
                }

                string activeKey = StreamForm.TabHitKey(activeTab);
                if (!hits.TryGetValue(activeKey, out var targetTab))
                    targetTab = hits[StreamForm.TabHitKey(vis[0])];

                if (tabIndX < 0f || tabIndW < 0f) { tabIndX = targetTab.X; tabIndW = targetTab.Width; }
                else
                {
                    if (Math.Abs(tabIndX - targetTab.X) > 0.5f)
                        Motion.SpringTo(this, "tabx", tabIndX, targetTab.X, v => { tabIndX = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.84f, epsilon: 0.2f);
                    if (Math.Abs(tabIndW - targetTab.Width) > 0.5f)
                        Motion.SpringTo(this, "tabw", tabIndW, targetTab.Width, v => { tabIndW = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.9f, epsilon: 0.2f);
                }
                Theme.FillAccent(g, new RectangleF(tabIndX, targetTab.Y, tabIndW, targetTab.Height), S(7), topHighlight: true);

                for (int i = 0; i < vis.Count; i++)
                {
                    var tab = vis[i];
                    if (!hits.TryGetValue(StreamForm.TabHitKey(tab), out var tr)) continue;
                    TextRenderer.DrawText(g, StreamForm.TabLabel(tab), fBold, tr, activeTab == tab ? Theme.Ink : Theme.Sub, Ux.C);
                }
            }

            void DrawInlineToast(Graphics g)
            {
                if (string.IsNullOrEmpty(inlineToastText) || inlineToastAlpha <= 0.01f) return;
                int tw = MeasureSingleWidth(inlineToastText, fBold);
                int pw = Math.Min(Width - S(40), tw + S(32));
                int ph = S(34);
                var r = new Rectangle((Width - pw) / 2, Height - S(20) - ph, pw, ph);
                byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(235 * inlineToastAlpha)));
                Surface.DrawSmokedGlass(g, r, S(10), a, s);
                Color fg = Color.FromArgb((int)Math.Round(255 * inlineToastAlpha), Theme.Text);
                TextRenderer.DrawText(g, inlineToastText, fBold, r, fg, Ux.C);
            }

            // shared with the Sources tab (StreamUi), so both draw the same search bar
            void DrawSearchBar(Graphics g, Rectangle r, TextBox box, string placeholder, string clearKey) =>
                StreamUi.DrawSearchBar(g, s, r, box, placeholder, fBody, clearRect, hoverKey == clearKey);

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

            void DrawFilterPill(Graphics g, Rectangle r, string text, bool active, bool hover) =>
                StreamUi.DrawFilterPill(g, s, r, text, active, hover, fSmall);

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

                if (hits.TryGetValue("source", out var srcR))
                    DrawDropPill(g, srcR, SelectedSourceLabel, hoverKey == "source", !string.IsNullOrEmpty(selectedSourceUrl));
                bool groupActive = !string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase);
                DrawDropPill(g, hits["group"], "Group: " + groupFilter, hoverKey == "group", groupActive);
                DrawDropPill(g, hits["sort"], "Sort: " + SortLabel, hoverKey == "sort", false);

                if (!rssContextRect.IsEmpty && rssContextEntry != null)
                    DrawRssContextStrip(g);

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

            void DrawRssContextStrip(Graphics g)
            {
                var r = rssContextRect;
                Surface.DrawElevatedCard(g, r, S(8), s);

                int rightLimit = r.Right - S(8);
                if (hits.TryGetValue("ctx:close", out var cr))
                {
                    bool hot = hoverKey == "ctx:close";
                    if (hot) Theme.Fill(g, cr, Theme.CardHi, cr.Height / 2f);
                    float cx = cr.X + cr.Width / 2f, cy = cr.Y + cr.Height / 2f, d = S(3.5f);
                    using (var pen = new Pen(hot ? Theme.Text : Theme.Sub, Math.Max(1.3f, 1.4f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                        g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                    }
                    rightLimit = Math.Min(rightLimit, cr.X - S(8));
                }

                if (hits.TryGetValue("ctx:lang", out var lr))
                {
                    bool hot = hoverKey == "ctx:lang";
                    string langLbl = rssContextUsingEnglish ? "Try Romaji title" : "Try English title";
                    Theme.Fill(g, lr, hot ? Theme.CardHover : Theme.CardSoft, S(6));
                    Theme.Stroke(g, new RectangleF(lr.X + 0.5f, lr.Y + 0.5f, lr.Width - 1, lr.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(6), Math.Max(1, s));
                    TextRenderer.DrawText(g, langLbl, fSmall, lr, hot ? Theme.Text : Theme.Sub, Ux.C);
                    rightLimit = Math.Min(rightLimit, lr.X - S(8));
                }

                if (hits.TryGetValue("ctx:nextep", out var er) && rssContextEntry.NextEpisode > 0)
                {
                    bool hot = hoverKey == "ctx:nextep";
                    string epLbl = "Next: Ep " + rssContextEntry.NextEpisode.ToString("00", CultureInfo.InvariantCulture);
                    if (rssNextEpFilterActive)
                        Theme.FillAccent(g, er, S(6), hot ? 1f : 0f, 0f, topHighlight: true);
                    else
                    {
                        Theme.Fill(g, er, hot ? Theme.CardHover : Theme.AccentSoft, S(6));
                        Theme.Stroke(g, new RectangleF(er.X + 0.5f, er.Y + 0.5f, er.Width - 1, er.Height - 1), Theme.Accent, S(6), Math.Max(1, s));
                    }
                    TextRenderer.DrawText(g, epLbl, fSmall, er, rssNextEpFilterActive ? Theme.Ink : Theme.Accent, Ux.C);
                    rightLimit = Math.Min(rightLimit, er.X - S(8));
                }

                var titleRect = new Rectangle(r.X + S(12), r.Y, Math.Max(S(40), rightLimit - (r.X + S(12))), r.Height);
                MixedText.Draw(g, rssContextEntry.DisplayTitle ?? "", fBold, titleRect, Theme.Text);
            }

            void DrawNyaaRow(Graphics g, NyaaItem item, Rectangle r, int titleH, bool hover, bool dlHover, bool dlPressed)
            {
                bool matchesNext = rssContextEntry != null && rssContextEntry.NextEpisode > 0 &&
                    TrackerListClient.MatchesNextEpisode(item.Title, rssContextEntry.NextEpisode);
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = matchesNext
                    ? (hover ? Theme.Accent : Color.FromArgb(145, Theme.Accent))
                    : (hover ? Theme.Border : Theme.Hairline);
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
                if (!string.IsNullOrEmpty(item.InfoHash) && torboxCachedHashes.Contains(item.InfoHash))
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, "Cached", Theme.AccentSoft, Theme.Accent);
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

            // --- My List Tab Painting ---
            Rectangle PosterCardRect(int index)
            {
                int row = index / Math.Max(1, posterCols);
                int col = index % Math.Max(1, posterCols);
                return new Rectangle(
                    listArea.X + col * (posterCardW + posterGap),
                    listArea.Y + row * (posterCardH + posterGap) - sc.Value,
                    posterCardW,
                    posterCardH);
            }

            int PosterAt(Point p)
            {
                if (activeTab != StreamTab.MyList || listLoading || !string.IsNullOrEmpty(listError) || listShown.Count == 0) return -1;
                if (!listArea.Contains(p)) return -1;
                if (contentHeight > listArea.Height && p.X >= listArea.Right - S(12)) return -1;
                int relY = p.Y - listArea.Y + sc.Value;
                int relX = p.X - listArea.X;
                if (relY < 0 || relX < 0) return -1;
                int stepY = posterCardH + posterGap;
                int stepX = posterCardW + posterGap;
                int row = relY / Math.Max(1, stepY);
                int col = relX / Math.Max(1, stepX);
                if (col < 0 || col >= posterCols) return -1;
                int idx = row * posterCols + col;
                if (idx < 0 || idx >= listShown.Count) return -1;
                return PosterCardRect(idx).Contains(p) ? idx : -1;
            }

            void DrawMyListTab(Graphics g)
            {
                DrawSearchBar(g, searchRect, listSearchBox, "Filter your anime list...", "mylist:clear");

                // Status filter pills
                var statuses = new[]
                {
                    TrackerListStatus.Watching,
                    TrackerListStatus.PlanToWatch,
                    TrackerListStatus.OnHold,
                    TrackerListStatus.Completed,
                    TrackerListStatus.Dropped,
                };
                for (int i = 0; i < statuses.Length; i++)
                {
                    var stVal = statuses[i];
                    string key = "mylist:status:" + ((int)stVal).ToString(CultureInfo.InvariantCulture);
                    if (!hits.TryGetValue(key, out var pr)) continue;
                    int cnt = listCounts != null && listCounts.TryGetValue(stVal, out int c) ? c : 0;
                    string lbl = TrackerListClient.StatusLabel(stVal) + " " + cnt.ToString(CultureInfo.InvariantCulture);
                    StreamUi.DrawStatusPill(g, s, pr, lbl, listStatus == stVal, hoverKey == key, fSmall);
                }

                // Optional MAL / AniList switcher
                if (hits.TryGetValue("mylist:prov:mal", out var malR) && hits.TryGetValue("mylist:prov:anilist", out var alR))
                {
                    var swBg = Rectangle.Inflate(Rectangle.Union(malR, alR), S(2), S(2));
                    Theme.Fill(g, swBg, Theme.CardSoft, S(8));
                    DrawFilterPill(g, malR, "MAL", string.Equals(listProvider, "mal", StringComparison.OrdinalIgnoreCase), hoverKey == "mylist:prov:mal");
                    DrawFilterPill(g, alR, "AniList", string.Equals(listProvider, "anilist", StringComparison.OrdinalIgnoreCase), hoverKey == "mylist:prov:anilist");
                }

                // Subtle icon-only Refresh button
                if (hits.TryGetValue("mylist:refresh", out var refR))
                {
                    bool hot = hoverKey == "mylist:refresh";
                    bool prs = pressedKey == "mylist:refresh";
                    Theme.Fill(g, refR, prs ? Theme.CardPress : hot ? Theme.CardHover : Theme.Card, S(7));
                    Theme.Stroke(g, new RectangleF(refR.X + 0.5f, refR.Y + 0.5f, refR.Width - 1, refR.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(7), Math.Max(1, s));
                    using (var fIcon = Theme.Icons(9.5f, s))
                        Theme.Glyph(g, Theme.GRefresh, fIcon, refR, hot ? Theme.Text : Theme.Sub);
                }

                g.SetClip(listArea);
                if (listLoading && listShown.Count == 0)
                {
                    TextRenderer.DrawText(g, "Loading your list...", fBody, listArea, Theme.Dim, Ux.C);
                }
                else if (!string.IsNullOrEmpty(listError))
                {
                    var msgR = new Rectangle(listArea.X, listArea.Y + listArea.Height / 2 - S(22), listArea.Width, S(24));
                    TextRenderer.DrawText(g, listError, fBody, msgR, Theme.Sub, Ux.C);
                    if (hits.TryGetValue("mylist:retry", out var retryR))
                        DrawButton(g, retryR, "Retry", true, hoverKey == "mylist:retry", pressedKey == "mylist:retry", true);
                }
                else if (listShown.Count == 0)
                {
                    string q = (listSearchBox.Text ?? "").Trim();
                    string emptyMsg = q.Length > 0 ? "No matches for \"" + q + "\"" : "No anime in " + TrackerListClient.StatusLabel(listStatus);
                    TextRenderer.DrawText(g, emptyMsg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int firstVis = int.MaxValue, lastVis = -1;
                    for (int i = 0; i < listShown.Count; i++)
                    {
                        var cr = PosterCardRect(i);
                        if (cr.Bottom < listArea.Y || cr.Top > listArea.Bottom) continue;
                        if (i < firstVis) firstVis = i;
                        if (i > lastVis) lastVis = i;
                        DrawPosterCard(g, listShown[i], cr, i == hoveredPoster, i == pressedPoster);
                    }
                    if (lastVis >= firstVis) RequestVisibleMyListPosters(firstVis, lastVis);
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawPosterCard(Graphics g, TrackerListEntry entry, Rectangle r, bool hover, bool pressed)
            {
                string posterKey = !string.IsNullOrWhiteSpace(entry.PosterUrl) ? entry.PosterUrl : entry.PosterFallbackUrl;
                var grid = new StreamUi.Grid { Gap = posterGap, Cols = posterCols, CardW = posterCardW, CardH = posterCardH, ImgH = posterImgH };
                float frac = entry.TotalEpisodes > 0 && entry.WatchedEpisodes > 0 ? (float)entry.WatchedEpisodes / entry.TotalEpisodes : 0f;
                StreamUi.DrawPosterCard(g, s, r, grid, titleLineH, entry.DisplayTitle, f.trackerList?.GetCachedPoster(posterKey),
                    entry.ProgressLabel, frac, entry.IsRewatching, hover, pressed, fHeading, fTitle, fBadge);
            }

            // --- Downloads Tab Painting (UI Preview + Read-Only Scan) ---
            int DownloadsGridTopOffset => dlActiveSectionH > 0 ? dlActiveSectionH + S(24) : 0;

            Rectangle DownloadCardRect(int index)
            {
                int row = index / Math.Max(1, dlGridCols);
                int col = index % Math.Max(1, dlGridCols);
                return new Rectangle(
                    listArea.X + col * (dlCardW + dlGap),
                    listArea.Y + DownloadsGridTopOffset + row * (dlCardH + dlGap) - sc.Value,
                    dlCardW,
                    dlCardH);
            }

            int DownloadCardAt(Point p)
            {
                if (activeTab != StreamTab.Downloads || dlItems.Count == 0) return -1;
                if (!listArea.Contains(p)) return -1;
                if (contentHeight > listArea.Height && p.X >= listArea.Right - S(12)) return -1;
                int relY = p.Y - listArea.Y + sc.Value - DownloadsGridTopOffset;
                int relX = p.X - listArea.X;
                if (relY < 0 || relX < 0) return -1;
                int stepY = dlCardH + dlGap;
                int stepX = dlCardW + dlGap;
                int row = relY / Math.Max(1, stepY);
                int col = relX / Math.Max(1, stepX);
                if (col < 0 || col >= dlGridCols) return -1;
                int idx = row * dlGridCols + col;
                if (idx < 0 || idx >= dlItems.Count) return -1;
                return DownloadCardRect(idx).Contains(p) ? idx : -1;
            }

            void DrawDownloadsTab(Graphics g)
            {
                // Header strip: Breadcrumb bar on left, Sample preview toggle + Open folder icon on right
                if (hits.TryGetValue("dl:back", out var backR))
                {
                    bool hot = hoverKey == "dl:back";
                    Theme.Fill(g, backR, hot ? Theme.CardHover : Theme.Card, S(7));
                    Theme.Stroke(g, new RectangleF(backR.X + 0.5f, backR.Y + 0.5f, backR.Width - 1, backR.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(7), Math.Max(1, s));
                    using (var fIcon = Theme.Icons(8.5f, s))
                        Theme.Glyph(g, Theme.GBack, fIcon, backR, hot ? Theme.Text : Theme.Sub);
                }

                var crumbs = dlNav.BreadcrumbLabels();
                for (int i = 0; i < crumbs.Count; i++)
                {
                    string key = "dl:crumb:" + (i - 1).ToString(CultureInfo.InvariantCulture);
                    if (!hits.TryGetValue(key, out var cr)) continue;
                    bool isLast = i == crumbs.Count - 1;
                    bool hot = hoverKey == key && !isLast;
                    if (hot) Theme.Fill(g, cr, Theme.CardHi, S(6));
                    TextRenderer.DrawText(g, crumbs[i], isLast ? fBold : fBody, cr, isLast ? Theme.Text : (hot ? Theme.Text : Theme.Sub), SingleClipL);
                    if (!isLast)
                        TextRenderer.DrawText(g, ">", fSmall, new Rectangle(cr.Right, cr.Y, S(14), cr.Height), Theme.Dim, Ux.C);
                }

                if (hits.TryGetValue("dl:openfolder", out var ofR))
                {
                    bool hot = hoverKey == "dl:openfolder";
                    bool prs = pressedKey == "dl:openfolder";
                    Theme.Fill(g, ofR, prs ? Theme.CardPress : hot ? Theme.CardHover : Theme.Card, S(7));
                    Theme.Stroke(g, new RectangleF(ofR.X + 0.5f, ofR.Y + 0.5f, ofR.Width - 1, ofR.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(7), Math.Max(1, s));
                    using (var fIcon = Theme.Icons(9.5f, s))
                        Theme.Glyph(g, Theme.GOpen, fIcon, ofR, hot ? Theme.Text : Theme.Sub);
                }

                bool hasActive = dlNav.IsRoot && dlActive.Count > 0;
                if (!hasActive && dlItems.Count == 0 && !dlEmptyCardRect.IsEmpty)
                {
                    var c = dlEmptyCardRect;
                    Surface.DrawElevatedCard(g, c, S(12), s);
                    using (var fIcon = Theme.Icons(18f, s))
                        Theme.Glyph(g, Theme.GOpen, fIcon, new Rectangle(c.X, c.Y + S(18), c.Width, S(28)), Theme.Dim);
                    TextRenderer.DrawText(g, "No downloads yet", fHeading,
                        new Rectangle(c.X + S(16), c.Y + S(52), c.Width - S(32), S(24)), Theme.Text, Ux.C);
                    TextRenderer.DrawText(g, "Saved downloads from Blend will appear here.", fSmall,
                        new Rectangle(c.X + S(16), c.Y + S(78), c.Width - S(32), S(20)), Theme.Sub, Ux.C);
                    if (hits.TryGetValue("dl:emptyopen", out var btnR))
                        DrawButton(g, btnR, "Open folder", false, hoverKey == "dl:emptyopen", pressedKey == "dl:emptyopen", true);
                    return;
                }

                g.SetClip(listArea);
                int availW = Math.Max(S(240), listArea.Width - (contentHeight > listArea.Height ? S(12) : 0));

                // Active downloads section at root
                if (hasActive)
                {
                    int y = listArea.Y - sc.Value;
                    TextRenderer.DrawText(g, "Active downloads", fBold, new Rectangle(listArea.X + S(2), y, availW, S(20)), Theme.Sub, SingleClipL);
                    y += S(22);
                    int cardH = S(64);
                    for (int i = 0; i < dlActive.Count; i++)
                    {
                        var cr = new Rectangle(listArea.X, y, availW, cardH);
                        if (cr.Bottom >= listArea.Y && cr.Top <= listArea.Bottom)
                        {
                            var pauseR = i < dlActivePauseRects.Count ? dlActivePauseRects[i] : Rectangle.Empty;
                            var cancelR = i < dlActiveCancelRects.Count ? dlActiveCancelRects[i] : Rectangle.Empty;
                            DrawActiveDownloadCard(g, dlActive[i], cr, pauseR, cancelR, i == hoveredDlActPause, i == hoveredDlActCancel);
                        }
                        y += cardH + S(8);
                    }
                    y += S(8);
                    if (dlItems.Count > 0)
                        TextRenderer.DrawText(g, "Library", fBold, new Rectangle(listArea.X + S(2), y, availW, S(20)), Theme.Sub, SingleClipL);
                }

                int firstVis = int.MaxValue, lastVis = -1;
                for (int i = 0; i < dlItems.Count; i++)
                {
                    var cr = DownloadCardRect(i);
                    if (cr.Bottom >= listArea.Y && cr.Top <= listArea.Bottom)
                    {
                        if (i < firstVis) firstVis = i;
                        if (i > lastVis) lastVis = i;
                        DrawDownloadLibraryCard(g, dlItems[i], cr, i == hoveredDlCard, i == pressedDlCard);
                    }
                }
                if (lastVis >= firstVis) { RequestVisibleDownloadThumbs(firstVis, lastVis); RequestVisibleFolderPosters(firstVis, lastVis); }

                if (contentHeight > listArea.Height) sc.DrawBar(g);
                g.ResetClip();
            }

            void DrawActiveDownloadCard(Graphics g, DownloadItem act, Rectangle r, Rectangle pauseR, Rectangle cancelR, bool pauseHot, bool cancelHot)
            {
                Surface.DrawElevatedCard(g, r, S(9), s);
                int rightLim = (!pauseR.IsEmpty ? pauseR.X : r.Right) - S(10);

                // Top row: Title + mode badge
                int badgeW = MeasureSingleWidth(act.ModeBadge, fBadge) + S(14);
                var badgeR = new Rectangle(rightLim - badgeW, r.Y + S(10), badgeW, S(19));
                Theme.Fill(g, badgeR, Theme.AccentSoft, S(5));
                TextRenderer.DrawText(g, act.ModeBadge, fBadge, badgeR, Theme.Accent, Ux.C);

                var titleR = new Rectangle(r.X + S(12), r.Y + S(9), Math.Max(S(60), badgeR.X - S(8) - (r.X + S(12))), S(20));
                TextRenderer.DrawText(g, act.Title ?? "", fTitle, titleR, Theme.Text, SingleClipL);

                // Middle: Accent progress bar
                int barY = r.Y + S(35);
                int barH = S(4);
                var trackR = new RectangleF(r.X + S(12), barY, Math.Max(S(40), rightLim - (r.X + S(12))), barH);
                Theme.Fill(g, trackR, Theme.Track, barH / 2f);
                float frac = Math.Max(0f, Math.Min(1f, (float)(act.Percent / 100.0)));
                if (frac > 0.01f)
                    Theme.Fill(g, new RectangleF(trackR.X, trackR.Y, Math.Max(barH, trackR.Width * frac), barH),
                        act.State == DownloadState.Failed ? ErrorCoral : Theme.Accent, barH / 2f);

                // Bottom: percentage + speed/ETA
                int pct = (int)Math.Round(Math.Max(0, Math.Min(100, act.Percent)));
                string detail = act.State == DownloadState.Failed
                    ? (!string.IsNullOrWhiteSpace(act.ErrorMessage) ? act.ErrorMessage : "Failed")
                    : DownloadManager.FormatSpeedEta(act.BytesPerSec, act.EtaSeconds, act.IsPaused);
                string sub = (act.IsBatch ? "Episode " + act.BatchIndex.ToString(CultureInfo.InvariantCulture) + "/" + act.BatchTotal.ToString(CultureInfo.InvariantCulture) + " · " : "") +
                    pct.ToString(CultureInfo.InvariantCulture) + "% · " + detail;
                TextRenderer.DrawText(g, sub, fSmall, new Rectangle(r.X + S(12), barY + S(7), (int)trackR.Width, S(16)), Theme.Dim, SingleClipL);

                // Pause / Resume & Cancel icon buttons
                if (!pauseR.IsEmpty)
                {
                    if (pauseHot) Theme.Fill(g, pauseR, Theme.CardHi, S(6));
                    using (var fIcon = Theme.Icons(8.5f, s))
                        Theme.Glyph(g, (act.IsPaused || act.State == DownloadState.Failed) ? Theme.GPlay : Theme.GPause, fIcon, pauseR, pauseHot ? Theme.Text : Theme.Sub);
                }
                if (!cancelR.IsEmpty)
                {
                    if (cancelHot) Theme.Fill(g, cancelR, Color.FromArgb(55, Theme.Red), S(6));
                    using (var fIcon = Theme.Icons(8.5f, s))
                        Theme.Glyph(g, Theme.GClose, fIcon, cancelR, cancelHot ? Theme.Red : Theme.Sub);
                }
            }

            void DrawDownloadLibraryCard(Graphics g, DownloadLibraryItem item, Rectangle r, bool hover, bool pressed)
            {
                int lift = hover && !pressed ? S(2) : 0;
                var dr = new Rectangle(r.X, r.Y - lift, r.Width, r.Height);
                Surface.DrawElevatedCard(g, dr, S(10), s, hover ? 1f : 0f, pressed ? 1f : 0f);

                var thumbR = new Rectangle(dr.X + S(6), dr.Y + S(6), Math.Max(S(20), dr.Width - S(12)), dlThumbH);

                if (item.IsFolder)
                {
                    // Subtle stacked folder tab behind thumbnail
                    var backTab = new Rectangle(thumbR.X + S(10), thumbR.Y, thumbR.Width - S(20), S(10));
                    Theme.Fill(g, backTab, Theme.CardHi, S(5));
                    var mainThumb = new Rectangle(thumbR.X, thumbR.Y + S(4), thumbR.Width, Math.Max(S(16), thumbR.Height - S(4)));
                    Theme.FillGradient(g, mainThumb, Theme.CardSoft, Theme.FieldTop, S(7));
                    Theme.Stroke(g, new RectangleF(mainThumb.X + 0.5f, mainThumb.Y + 0.5f, mainThumb.Width - 1, mainThumb.Height - 1),
                        hover ? Theme.BorderHover : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(7), Math.Max(1, s));

                    string folderCover = f.st.FolderPosters && !item.IsLinkedRoot ? f.folderPosters.Cached(item.Name) : null;
                    var folderPoster = folderCover != null ? f.trackerList.GetCachedPoster(folderCover, true) : null;
                    if (folderPoster != null)
                    {
                        // the cover fills the whole tile: scaled to the tile's width, the part that shows starts a quarter of the way down
                        var stPoster = g.Save();
                        using (var clipPath = Theme.Round(mainThumb, S(7)))
                        {
                            g.SetClip(clipPath, CombineMode.Intersect);
                            float srcH = Math.Min(folderPoster.Height, folderPoster.Width * mainThumb.Height / (float)Math.Max(1, mainThumb.Width));
                            var src = new RectangleF(0, (folderPoster.Height - srcH) * 0.25f, folderPoster.Width, srcH);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(folderPoster, mainThumb, src, GraphicsUnit.Pixel);
                        }
                        g.Restore(stPoster);
                        Theme.Stroke(g, new RectangleF(mainThumb.X + 0.5f, mainThumb.Y + 0.5f, mainThumb.Width - 1, mainThumb.Height - 1),
                            hover ? Theme.BorderHover : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(7), Math.Max(1, s));
                    }
                    else
                    {
                        using (var fIcon = Theme.Icons(18f, s))
                            Theme.Glyph(g, Theme.GOpen, fIcon, mainThumb, hover ? Theme.Accent : Theme.Sub);
                    }

                    if (item.IsLinkedRoot)
                    {
                        string tag = item.IsCloudOnly ? "Cloud" : "Linked";
                        int tw = MeasureSingleWidth(tag, fBadge) + S(12);
                        var tR = new Rectangle(mainThumb.X + S(6), mainThumb.Y + S(6), tw, S(19));
                        Theme.Fill(g, tR, Theme.PosterChip, S(5));
                        Theme.Stroke(g, new RectangleF(tR.X + 0.5f, tR.Y + 0.5f, tR.Width - 1, tR.Height - 1),
                            item.IsCloudOnly ? Color.FromArgb(145, Theme.Accent) : Color.FromArgb(64, 255, 255, 255), S(5), 1f);
                        TextRenderer.DrawText(g, tag, fBadge, tR, item.IsCloudOnly ? Theme.Accent : Theme.Sub, Ux.C);
                    }

                    if (hover && CanChangePoster(item))
                    {
                        var pbR = PosterBtnRect(dr);
                        bool pbHot = pbR.Contains(PointToClient(Control.MousePosition));
                        Theme.Fill(g, pbR, pbHot ? Theme.Accent : Theme.PosterChip, S(5));
                        TextRenderer.DrawText(g, "Change poster", fBadge, pbR, pbHot ? Color.White : Theme.Text, Ux.C);
                    }

                    string epBadge = item.EpisodeCount == 1 ? "1 ep" : item.EpisodeCount.ToString(CultureInfo.InvariantCulture) + " eps";
                    int bw = MeasureSingleWidth(epBadge, fBadge) + S(12);
                    var bR = new Rectangle(mainThumb.Right - S(6) - bw, mainThumb.Bottom - S(6) - S(19), bw, S(19));
                    Theme.Fill(g, bR, Theme.PosterChip, S(5));
                    TextRenderer.DrawText(g, epBadge, fBadge, bR, Theme.Text, Ux.C);
                }
                else
                {
                    var thumbImg = item.IsCloudOnly ? null : f.thumbCache?.TryCached(item.FullPath);
                    var stClip = g.Save();
                    using (var clipPath = Theme.Round(thumbR, S(7)))
                    {
                        g.SetClip(clipPath, CombineMode.Intersect);
                        if (thumbImg != null)
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(thumbImg, thumbR);
                            if (hover)
                                g.FillRectangle(Theme.Brush(Theme.PosterHoverShade), thumbR);
                        }
                        else
                        {
                            Theme.FillGradient(g, thumbR, Theme.CardSoft, Theme.FieldTop, S(7));
                        }
                    }
                    g.Restore(stClip);

                    Theme.Stroke(g, new RectangleF(thumbR.X + 0.5f, thumbR.Y + 0.5f, thumbR.Width - 1, thumbR.Height - 1),
                        hover ? Theme.BorderHover : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(7), Math.Max(1, s));

                    if (item.IsCloudOnly)
                    {
                        int cw = MeasureSingleWidth("Cloud", fBadge) + S(12);
                        var cR = new Rectangle(thumbR.Right - S(6) - cw, thumbR.Y + S(6), cw, S(19));
                        Theme.Fill(g, cR, Theme.PosterChip, S(5));
                        Theme.Stroke(g, new RectangleF(cR.X + 0.5f, cR.Y + 0.5f, cR.Width - 1, cR.Height - 1),
                            Color.FromArgb(145, Theme.Accent), S(5), 1f);
                        TextRenderer.DrawText(g, "Cloud", fBadge, cR, Theme.Accent, Ux.C);
                    }

                    if (thumbImg == null || hover)
                    {
                        int playSz = S(32);
                        var playR = new Rectangle(thumbR.X + (thumbR.Width - playSz) / 2, thumbR.Y + (thumbR.Height - playSz) / 2, playSz, playSz);
                        Theme.Fill(g, playR, hover ? Theme.Accent : Theme.PosterPlay, playSz / 2f);
                        using (var fIcon = Theme.Icons(10f, s))
                            Theme.Glyph(g, Theme.GPlay, fIcon, playR, hover ? Theme.Ink : Theme.Text);
                    }
                }

                var titleR = new Rectangle(dr.X + S(8), thumbR.Bottom + S(6), Math.Max(S(20), dr.Width - S(16)), titleLineH);
                MixedText.Draw(g, item.Name ?? "", fTitle, titleR, Theme.Text);
                var subR = new Rectangle(dr.X + S(8), titleR.Bottom + S(2), Math.Max(S(20), dr.Width - S(16)), S(16));
                TextRenderer.DrawText(g, item.Subtitle ?? "", fSmall, subR, Theme.Dim, SingleClipL);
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
            bool ListActive => !listArea.IsEmpty && (
                ActiveRowCount() > 0 ||
                (activeTab == StreamTab.MyList && listShown.Count > 0 && string.IsNullOrEmpty(listError)) ||
                (activeTab == StreamTab.Downloads && (dlItems.Count > 0 || (dlNav.IsRoot && dlActive.Count > 0))));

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
                int poster = PosterAt(e.Location);
                int dlCard = DownloadCardAt(e.Location);
                int dlActPause = -1, dlActCancel = -1;
                if (activeTab == StreamTab.Downloads && dlNav.IsRoot && dlActive.Count > 0)
                {
                    for (int i = 0; i < dlActivePauseRects.Count; i++)
                        if (dlActivePauseRects[i].Contains(e.Location)) { dlActPause = i; break; }
                    for (int i = 0; i < dlActiveCancelRects.Count; i++)
                        if (dlActiveCancelRects[i].Contains(e.Location)) { dlActCancel = i; break; }
                }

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
                Cursor = hk != null || row >= 0 || poster >= 0 || dlCard >= 0 || dlActPause >= 0 || dlActCancel >= 0 ? Cursors.Hand : Cursors.Default;
                bool onRemove = showingRecent && row >= 0 && RowRemoveRect(RowRectAt(row)).Contains(e.Location);
                if (hk != hoverKey || row != hoveredRow || dlRow != hoveredDlRow || onRemove != hoveredRemove ||
                    poster != hoveredPoster || dlCard != hoveredDlCard || dlActPause != hoveredDlActPause || dlActCancel != hoveredDlActCancel)
                {
                    hoveredRemove = onRemove;
                    hoverKey = hk;
                    hoveredRow = row;
                    hoveredDlRow = dlRow;
                    hoveredPoster = poster;
                    hoveredDlCard = dlCard;
                    hoveredDlActPause = dlActPause;
                    hoveredDlActCancel = dlActCancel;
                    Invalidate();
                }

                string wantTip = null;
                Rectangle tipAnchor = Rectangle.Empty;
                if (hk == "mylist:refresh" && hits.TryGetValue(hk, out var refTipR))
                {
                    wantTip = "Refresh list";
                    tipAnchor = refTipR;
                }
                else if (hk == "dl:openfolder" && hits.TryGetValue(hk, out var ofTipR))
                {
                    wantTip = "Open downloads folder";
                    tipAnchor = ofTipR;
                }
                else if (poster >= 0 && poster < listShown.Count)
                {
                    var pr = PosterCardRect(poster);
                    string t = listShown[poster].DisplayTitle;
                    int measured = TextRenderer.MeasureText(t, fTitle, new Size(Math.Max(S(20), pr.Width - S(16)), int.MaxValue), TitleMeasureFlags).Height;
                    if (measured > titleLineH * 2 + S(3))
                    {
                        wantTip = t;
                        tipAnchor = pr;
                    }
                }
                else if (onRemove)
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
                    wantTip = "Download options";
                    tipAnchor = dlAnchor;
                }
                else if (row >= 0 && row < rowTruncated.Count && rowTruncated[row])
                {
                    if (activeTab == StreamTab.Nyaa && row < shownItems.Count) wantTip = shownItems[row].Title;
                    else if (activeTab == StreamTab.MoviesSeries && mediaScreen == MediaScreen.Streams && row < streamItems.Count) wantTip = streamItems[row].CleanTitle;
                    tipAnchor = RowRectAt(row);
                }
                string tipKey = (dlRow >= 0 ? "dl:" + dlRow : poster >= 0 ? "p:" + poster : hk != null ? "h:" + hk : "row:" + row) + ":" + (wantTip ?? "");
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
                if (hoverKey != null || hoveredRow >= 0 || hoveredDlRow >= 0 || hoveredPoster >= 0 || hoveredDlCard >= 0 || hoveredDlActPause >= 0 || hoveredDlActCancel >= 0)
                {
                    hoverKey = null;
                    hoveredRow = -1;
                    hoveredDlRow = -1;
                    hoveredPoster = -1;
                    hoveredDlCard = -1;
                    hoveredDlActPause = -1;
                    hoveredDlActCancel = -1;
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
                    if (activeTab == StreamTab.MyList)
                    {
                        int pIdx = PosterAt(e.Location);
                        if (pIdx >= 0 && pIdx < listShown.Count) OpenPosterContextMenu(listShown[pIdx], e.Location);
                    }
                    else if (activeTab == StreamTab.Downloads)
                    {
                        int dIdx = DownloadCardAt(e.Location);
                        if (dIdx >= 0 && dIdx < dlItems.Count) OpenDownloadCardContextMenu(dlItems[dIdx], e.Location);
                    }
                    else if (IsDownloadableList)
                    {
                        int rRow = RowAt(e.Location);
                        if (rRow >= 0) OpenRowContextMenu(rRow, e.Location);
                    }
                    else if (activeTab == StreamTab.Magnet) OpenMagnetContextMenu(e.Location);
                    return;
                }
                if (e.Button != MouseButtons.Left) return;
                if (ListActive && sc.MouseDown(e)) return;
                pressedKey = HitAt(e.Location);
                if (pressedKey != null) { Invalidate(); return; }

                if (activeTab == StreamTab.MyList && searchRect.Contains(e.Location)) { listSearchBox.Focus(); return; }
                if (activeTab == StreamTab.MyList)
                {
                    int pIdx = PosterAt(e.Location);
                    if (pIdx >= 0) { pressedPoster = pIdx; Invalidate(); }
                    return;
                }
                if (activeTab == StreamTab.Downloads)
                {
                    if (dlNav.IsRoot && dlActive.Count > 0 && f.downloadManager != null)
                    {
                        for (int i = 0; i < dlActive.Count; i++)
                        {
                            if (i < dlActivePauseRects.Count && dlActivePauseRects[i].Contains(e.Location))
                            {
                                var act = dlActive[i];
                                if (act.IsPaused || act.State == DownloadState.Failed) f.downloadManager.Resume(act.Id);
                                else f.downloadManager.Pause(act.Id);
                                return;
                            }
                            if (i < dlActiveCancelRects.Count && dlActiveCancelRects[i].Contains(e.Location))
                            {
                                f.downloadManager.Cancel(dlActive[i].Id);
                                return;
                            }
                        }
                    }
                    int dIdx = DownloadCardAt(e.Location);
                    if (PosterBtnHit(dIdx, e.Location)) { pressedDlPosterBtn = dIdx; Invalidate(); return; }
                    if (dIdx >= 0) { pressedDlCard = dIdx; Invalidate(); }
                    return;
                }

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
                    PickDownloadableRow(row, DownloadMode.StreamOnly);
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
                        PickDownloadableRow(row, DownloadMode.StreamOnly);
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
                if (pressedPoster >= 0)
                {
                    int pIdx = pressedPoster;
                    pressedPoster = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && activeTab == StreamTab.MyList && pIdx < listShown.Count && PosterAt(e.Location) == pIdx)
                        ClickPoster(listShown[pIdx], e.Location);
                    return;
                }
                if (pressedDlPosterBtn >= 0)
                {
                    int bIdx = pressedDlPosterBtn;
                    pressedDlPosterBtn = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && PosterBtnHit(bIdx, e.Location)) ChangeFolderPoster(dlItems[bIdx]);
                    return;
                }
                if (pressedDlCard >= 0)
                {
                    int dIdx = pressedDlCard;
                    pressedDlCard = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && activeTab == StreamTab.Downloads && dIdx < dlItems.Count && DownloadCardAt(e.Location) == dIdx)
                        OpenDownloadItem(dlItems[dIdx]);
                    return;
                }
                if (pressedDlRow >= 0)
                {
                    int dlIdx = pressedDlRow;
                    pressedDlRow = -1;
                    Invalidate();
                    if (e.Button == MouseButtons.Left && IsDownloadableList && dlIdx < rowTops.Count)
                    {
                        var dlRect = RowDownloadRect(RowRectAt(dlIdx));
                        if (dlRect.Contains(e.Location))
                            OpenRowContextMenu(dlIdx, e.Location, dlRect);
                    }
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

                if (pk.StartsWith("mylist:status:", StringComparison.Ordinal))
                {
                    if (int.TryParse(pk.Substring(14), out int stInt) && Enum.IsDefined(typeof(TrackerListStatus), stInt))
                    {
                        listStatus = (TrackerListStatus)stInt;
                        ApplyMyListFilter();
                        hoveredPoster = -1;
                        sc.JumpTo(0);
                        DoLayout();
                        Invalidate();
                    }
                    return;
                }
                if (pk.StartsWith("dl:crumb:", StringComparison.Ordinal))
                {
                    if (int.TryParse(pk.Substring(9), out int segIdx))
                    {
                        dlNav.NavigateTo(segIdx);
                        RefreshDownloadsView();
                    }
                    return;
                }

                switch (pk)
                {
                    case "tab:nyaa": SetTab(StreamTab.Nyaa); break;
                    case "tab:mylist": SetTab(StreamTab.MyList); break;
                    case "tab:media": SetTab(StreamTab.MoviesSeries); break;
                    case "tab:magnet": SetTab(StreamTab.Magnet); break;
                    case "tab:downloads": SetTab(StreamTab.Downloads); break;
                    case "tab:sources": SetTab(StreamTab.Sources); break;
                    case "search:clear": searchBox.Text = ""; searchBox.Focus(); break;
                    case "mylist:clear": listSearchBox.Text = ""; listSearchBox.Focus(); break;
                    case "mylist:refresh": _ = LoadTrackerListAsync(forceRefresh: true); break;
                    case "mylist:retry": _ = LoadTrackerListAsync(forceRefresh: true); break;
                    case "mylist:prov:mal":
                        if (!string.Equals(listProvider, "mal", StringComparison.OrdinalIgnoreCase))
                        {
                            listProvider = "mal";
                            _ = LoadTrackerListAsync(forceRefresh: false);
                        }
                        break;
                    case "mylist:prov:anilist":
                        if (!string.Equals(listProvider, "anilist", StringComparison.OrdinalIgnoreCase))
                        {
                            listProvider = "anilist";
                            _ = LoadTrackerListAsync(forceRefresh: false);
                        }
                        break;
                    case "ctx:nextep":
                        rssNextEpFilterActive = !rssNextEpFilterActive;
                        ApplyFilterAndSort();
                        if (!loading && rawItems.Count > 0)
                            statusMessage = shownItems.Count == 0 ? "No releases matched Ep " + (rssContextEntry?.NextEpisode ?? 0).ToString("00", CultureInfo.InvariantCulture) : null;
                        DoLayout();
                        Invalidate();
                        break;
                    case "ctx:lang":
                        if (rssContextEntry != null && rssContextEntry.HasDistinctEnglishTitle)
                        {
                            rssContextUsingEnglish = !rssContextUsingEnglish;
                            string nextQ = rssContextUsingEnglish ? rssContextEntry.TitleEnglish.Trim() : rssContextEntry.DisplayTitle;
                            suppressContextClear = true;
                            try { searchBox.Text = nextQ; }
                            finally { suppressContextClear = false; }
                            debounce.Stop();
                            _ = RunSearchAsync();
                        }
                        break;
                    case "ctx:close":
                        rssContextEntry = null;
                        rssNextEpFilterActive = false;
                        rssContextUsingEnglish = false;
                        ApplyFilterAndSort();
                        DoLayout();
                        Invalidate();
                        break;
                    case "dl:back":
                        if (dlNav.GoBack()) RefreshDownloadsView();
                        break;
                    case "dl:openfolder":
                    case "dl:emptyopen":
                        OpenDownloadsFolderInExplorer();
                        break;
                    case "media:clear": mediaSearchBox.Text = ""; mediaSearchBox.Focus(); break;
                    case "cat:anime": if (category != NyaaCategory.AnimeEnglish) { category = NyaaCategory.AnimeEnglish; _ = RunSearchAsync(); } break;
                    case "cat:all": if (category != NyaaCategory.All) { category = NyaaCategory.All; _ = RunSearchAsync(); } break;
                    case "filter:trusted": trustedOnly = !trustedOnly; _ = RunSearchAsync(); break;
                    case "source": OpenSourceMenu(); break;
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
                    if (f.downloadManager != null)
                    {
                        f.downloadManager.Changed -= OnDownloadManagerChanged;
                        f.downloadManager.Completed -= OnDownloadManagerCompleted;
                    }
                    Motion.Cancel(this);
                    CancelPending();
                    debounce.Dispose();
                    mediaDebounce.Dispose();
                    toastTimer.Dispose();
                    hint.Dispose();
                    sc.Dispose();
                    fHeading?.Dispose(); fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fBadge?.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
