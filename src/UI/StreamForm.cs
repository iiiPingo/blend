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
    // Minimal Dark/OLED stream picker: search user-configured RSS feed (RSS) or paste a magnet / pick a .torrent file.
    sealed class StreamForm : Form
    {
        public const int DefaultWidth = 780, DefaultHeight = 560;
        public const int MinWidth = 640, MinHeight = 440;
        static readonly Color SeedGreen = Color.FromArgb(95, 208, 104);

        float s;
        readonly Settings st;
        readonly NyaaClient client = new NyaaClient();
        readonly View view;

        public event Action<string> StreamSelected;
        public NyaaClient ClientForTest => client;
        public float ScaleForTest => s;

        public StreamForm(float scale, Settings settings)
        {
            s = scale;
            st = settings;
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
        public void SetTabForTest(bool magnetTab) => view.SetTab(magnetTab);
        public void SetGroupForTest(string group) => view.SetGroupForTest(group);
        public void SetSortForTest(NyaaSort sort) => view.SetSortForTest(sort);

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
            if (keyData == Keys.Escape) { Close(); return true; }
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
            if (disposing) client.Dispose();
            base.Dispose(disposing);
        }

        void PickAndClose(string link)
        {
            if (string.IsNullOrWhiteSpace(link)) return;
            var cb = StreamSelected;
            Close();
            cb?.Invoke(link.Trim());
        }

        sealed class View : Control
        {
            const TextFormatFlags TitleWrapFlags =
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping;

            const TextFormatFlags TitleMeasureFlags =
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            readonly StreamForm f;
            float s;
            readonly SmoothScroller sc;
            readonly TextBox searchBox, magnetBox;
            readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 250 };
            readonly ToolTip tip = new ToolTip { InitialDelay = 450, ReshowDelay = 200 };
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

            Font fTitle, fBody, fBold, fSmall, fBadge;
            bool magnetTab;
            NyaaCategory category = NyaaCategory.AnimeEnglish;
            bool trustedOnly;
            NyaaSort sort = NyaaSort.Seeders;
            string groupFilter = NyaaClient.GroupAll;
            bool sampleMode;

            List<NyaaItem> rawItems = new List<NyaaItem>();
            List<NyaaItem> shownItems = new List<NyaaItem>();
            readonly List<int> rowTops = new List<int>();
            readonly List<int> rowHeights = new List<int>();
            readonly List<int> rowTitleHeights = new List<int>();
            readonly List<bool> rowTruncated = new List<bool>();
            int lastLayoutWidth = -1;
            int lastLayoutItemCount = -1;
            bool rowsDirty = true;
            long totalSeeds;

            bool loading;
            string statusMessage = "Search anime releases or paste a magnet link";
            string hoverKey, pressedKey, lastTipKey;
            int hoveredRow = -1;
            CancellationTokenSource searchCts;
            Rectangle listArea, summaryRect, searchRect, clearRect, magnetInputRect;
            int contentHeight;
            int titleLineH;

            public View(StreamForm form)
            {
                f = form;
                s = form.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Bg;
                BuildFonts();
                sc = new SmoothScroller(this, () => contentHeight - listArea.Height) { S = v => S(v), TopInset = () => listArea.Y };

                searchBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.Card,
                    ForeColor = Theme.Text,
                    Font = fBody,
                });
                searchBox.TextChanged += (o, e) =>
                {
                    sampleMode = false;
                    debounce.Stop();
                    if (!magnetTab) debounce.Start();
                    Invalidate();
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
                searchBox.GotFocus += (o, e) => Invalidate();
                searchBox.LostFocus += (o, e) => Invalidate();
                Controls.Add(searchBox);

                magnetBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.CardSoft,
                    ForeColor = Theme.Text,
                    Font = fBody,
                    Visible = false,
                });
                magnetBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        SubmitMagnet();
                    }
                };
                magnetBox.GotFocus += (o, e) => Invalidate();
                magnetBox.LostFocus += (o, e) => Invalidate();
                Controls.Add(magnetBox);

                debounce.Tick += (o, e) => { debounce.Stop(); _ = RunSearchAsync(); };
            }

            int S(float v) => (int)Math.Round(v * s);
            int RowGap => S(6);

            void BuildFonts()
            {
                var o1 = fTitle; var o2 = fBody; var o3 = fBold; var o4 = fSmall; var o5 = fBadge;
                fTitle = Theme.UiSemi(9.75f, s);
                fBody = Theme.Ui(9.75f, s);
                fBold = Theme.UiSemi(9.25f, s);
                fSmall = Theme.Ui(8.5f, s);
                fBadge = Theme.UiSemi(8f, s);
                o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
                titleLineH = Math.Max(S(18), TextRenderer.MeasureText("Ay", fTitle, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height);
                rowsDirty = true;
            }

            public void SetScale(float newScale)
            {
                s = newScale;
                BuildFonts();
                searchBox.Font = fBody;
                magnetBox.Font = fBody;
                DoLayout();
                sc.Fit();
                Invalidate();
            }

            public void FocusInitial()
            {
                DoLayout();
                if (magnetTab) { magnetBox.Focus(); magnetBox.SelectAll(); }
                else { searchBox.Focus(); searchBox.SelectAll(); }
            }

            public void SetTab(bool magnet)
            {
                if (magnetTab == magnet) return;
                magnetTab = magnet;
                PopupMenu.CloseCurrent();
                DoLayout();
                if (magnetTab) { magnetBox.Focus(); magnetBox.SelectAll(); }
                else { searchBox.Focus(); searchBox.SelectAll(); }
                Invalidate();
            }

            public void SetSampleItems(IList<NyaaItem> items, string query)
            {
                debounce.Stop();
                magnetTab = false;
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

            public void CancelPending()
            {
                debounce.Stop();
                var c = searchCts;
                searchCts = null;
                if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
            }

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
                CancelPending();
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

            void SubmitMagnet()
            {
                string link = (magnetBox.Text ?? "").Trim();
                if (link.Length == 0) return;
                f.PickAndClose(link);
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
                        f.PickAndClose(d.FileName);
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

            int MeasureDropPillWidth(string text, int minW)
            {
                int tw = TextRenderer.MeasureText(text, fSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                return Math.Max(S(minW), tw + S(32));
            }

            void RebuildRowMetrics()
            {
                int cardW = Math.Max(S(200), listArea.Width - S(10));
                if (!rowsDirty && lastLayoutWidth == cardW && lastLayoutItemCount == shownItems.Count) return;

                rowTops.Clear();
                rowHeights.Clear();
                rowTitleHeights.Clear();
                rowTruncated.Clear();

                int titleW = Math.Max(S(120), cardW - S(24));
                int maxTwoLines = titleLineH * 2;
                int y = 0;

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

                contentHeight = y;
                lastLayoutWidth = cardW;
                lastLayoutItemCount = shownItems.Count;
                rowsDirty = false;
            }

            void DoLayout()
            {
                hits.Clear();
                int pad = S(16);
                int topY = S(14);
                int topH = S(36);

                // Tabs on top right: RSS | Magnet / File
                int tab1W = S(68), tab2W = S(112), tabGap = S(4);
                int tabsW = tab1W + tab2W + tabGap + S(6);
                int tabsX = Width - pad - tabsW;
                hits["tab:nyaa"] = new Rectangle(tabsX + S(3), topY + S(3), tab1W, topH - S(6));
                hits["tab:magnet"] = new Rectangle(tabsX + S(3) + tab1W + tabGap, topY + S(3), tab2W, topH - S(6));

                // Search box on top left (visible on RSS tab)
                int searchW = Math.Max(S(180), tabsX - pad - S(12));
                searchRect = new Rectangle(pad, topY, searchW, topH);
                clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(6), S(24), S(24));
                if (!magnetTab && !string.IsNullOrEmpty(searchBox.Text)) hits["search:clear"] = clearRect;

                searchBox.Visible = !magnetTab;
                if (!magnetTab)
                {
                    int bh = searchBox.PreferredHeight;
                    int bx = searchRect.X + S(32);
                    int bw = Math.Max(S(60), searchRect.Width - S(66));
                    int by = searchRect.Y + (searchRect.Height - bh) / 2;
                    if (searchBox.Left != bx || searchBox.Top != by || searchBox.Width != bw || searchBox.Height != bh)
                        searchBox.SetBounds(bx, by, bw, bh);
                }

                if (!magnetTab)
                {
                    magnetBox.Visible = false;
                    int filterY = topY + topH + S(12);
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
                    int summaryH = shownItems.Count > 0 && !loading ? S(18) : 0;
                    summaryRect = summaryH > 0
                        ? new Rectangle(pad + S(2), summaryTop, Math.Max(S(200), Width - pad * 2 - S(4)), summaryH)
                        : Rectangle.Empty;

                    int listTop = summaryH > 0 ? summaryRect.Bottom + S(6) : filterY + filterH + S(12);
                    listArea = new Rectangle(pad, listTop, Math.Max(S(200), Width - pad * 2), Math.Max(S(100), Height - listTop - pad));
                    RebuildRowMetrics();
                }
                else
                {
                    int cardY = topY + topH + S(18);
                    int cardW = Math.Max(S(240), Width - pad * 2);
                    magnetInputRect = new Rectangle(pad + S(16), cardY + S(42), cardW - S(32), S(36));
                    magnetBox.Visible = true;
                    int bh = magnetBox.PreferredHeight;
                    int bx = magnetInputRect.X + S(10);
                    int bw = Math.Max(S(60), magnetInputRect.Width - S(20));
                    int by = magnetInputRect.Y + (magnetInputRect.Height - bh) / 2;
                    if (magnetBox.Left != bx || magnetBox.Top != by || magnetBox.Width != bw || magnetBox.Height != bh)
                        magnetBox.SetBounds(bx, by, bw, bh);

                    int btnY = magnetInputRect.Bottom + S(14);
                    hits["magnet:play"] = new Rectangle(pad + S(16), btnY, S(116), S(34));
                    hits["magnet:browse"] = new Rectangle(pad + S(142), btnY, S(168), S(34));
                    summaryRect = Rectangle.Empty;
                    listArea = Rectangle.Empty;
                    contentHeight = 0;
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

            protected override void OnPaint(PaintEventArgs e)
            {
                DoLayout();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                DrawTopBar(g);
                if (magnetTab) DrawMagnetTab(g);
                else DrawNyaaTab(g);
            }

            void DrawTopBar(Graphics g)
            {
                // Tabs pill container
                var t1 = hits["tab:nyaa"];
                var t2 = hits["tab:magnet"];
                var tabsBg = Rectangle.Inflate(Rectangle.Union(t1, t2), S(3), S(3));
                Theme.Fill(g, tabsBg, Theme.CardSoft, S(9));
                Theme.Stroke(g, new RectangleF(tabsBg.X + 0.5f, tabsBg.Y + 0.5f, tabsBg.Width - 1, tabsBg.Height - 1), Theme.Hairline, S(9), Math.Max(1, s));

                DrawTabPill(g, t1, "RSS", !magnetTab, hoverKey == "tab:nyaa");
                DrawTabPill(g, t2, "Magnet / File", magnetTab, hoverKey == "tab:magnet");

                if (!magnetTab)
                {
                    bool focused = searchBox.Focused;
                    Theme.Fill(g, searchRect, Theme.Card, S(9));
                    Color edge = focused ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
                    Theme.Stroke(g, new RectangleF(searchRect.X + 0.5f, searchRect.Y + 0.5f, searchRect.Width - 1, searchRect.Height - 1), edge, S(9), Math.Max(1, focused ? s * 1.4f : s));

                    float ix = searchRect.X + S(12), iy = searchRect.Y + searchRect.Height / 2f - S(6);
                    using (var pen = new Pen(focused ? Theme.Accent : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawEllipse(pen, ix, iy, S(9.5f), S(9.5f));
                        g.DrawLine(pen, ix + S(8.2f), iy + S(8.2f), ix + S(12), iy + S(12));
                    }

                    if (string.IsNullOrEmpty(searchBox.Text) && !focused)
                        TextRenderer.DrawText(g, "Search releases...", fBody, new Rectangle(searchRect.X + S(32), searchRect.Y, searchRect.Width - S(42), searchRect.Height), Theme.Dim, Ux.L);

                    if (!string.IsNullOrEmpty(searchBox.Text))
                    {
                        if (hoverKey == "search:clear") Theme.Fill(g, clearRect, Theme.CardHi, clearRect.Height / 2f);
                        float cx = clearRect.X + clearRect.Width / 2f, cy = clearRect.Y + clearRect.Height / 2f, rad = S(3.8f);
                        using (var pen = new Pen(hoverKey == "search:clear" ? Theme.Text : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        {
                            g.DrawLine(pen, cx - rad, cy - rad, cx + rad, cy + rad);
                            g.DrawLine(pen, cx + rad, cy - rad, cx - rad, cy + rad);
                        }
                    }
                }
                else
                {
                    TextRenderer.DrawText(g, "Open magnet link or .torrent file", fTitle,
                        new Rectangle(S(16), searchRect.Y, searchRect.Width, searchRect.Height), Theme.Text, Ux.L);
                }
            }

            void DrawTabPill(Graphics g, Rectangle r, string text, bool active, bool hover)
            {
                if (active) Theme.Fill(g, r, Theme.Accent, S(7));
                else if (hover) Theme.Fill(g, r, Theme.CardHi, S(7));
                TextRenderer.DrawText(g, text, fBold, r, active ? Theme.Ink : Theme.Sub, Ux.C);
            }

            void DrawDropPill(Graphics g, Rectangle r, string text, bool hover, bool activeTint)
            {
                Color bg = activeTint ? (hover ? Theme.CardHover : Theme.AccentSoft) : (hover ? Theme.CardHover : Theme.Card);
                Color edge = activeTint ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
                Color fg = activeTint ? Theme.Accent : Theme.Text;
                Theme.Fill(g, r, bg, S(8));
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, text, fSmall, new Rectangle(r.X + S(10), r.Y, Math.Max(0, r.Width - S(24)), r.Height), fg, Ux.L);
                using (var fGlyph = Theme.Icons(7f, s))
                    Theme.Glyph(g, "", fGlyph, new Rectangle(r.Right - S(20), r.Y, S(16), r.Height), activeTint ? Theme.Accent : Theme.Sub);
            }

            void DrawNyaaTab(Graphics g)
            {
                // Category segmented toggle: Anime (EN) | All
                var ca = hits["cat:anime"];
                var call = hits["cat:all"];
                var catBg = Rectangle.Inflate(Rectangle.Union(ca, call), S(2), S(2));
                Theme.Fill(g, catBg, Theme.CardSoft, S(8));
                DrawFilterPill(g, ca, "Anime (EN)", category == NyaaCategory.AnimeEnglish, hoverKey == "cat:anime");
                DrawFilterPill(g, call, "All", category == NyaaCategory.All, hoverKey == "cat:all");

                // Trusted toggle pill
                var tr = hits["filter:trusted"];
                Theme.Fill(g, tr, trustedOnly ? Theme.AccentSoft : hoverKey == "filter:trusted" ? Theme.CardHi : Theme.Card, S(8));
                Theme.Stroke(g, new RectangleF(tr.X + 0.5f, tr.Y + 0.5f, tr.Width - 1, tr.Height - 1),
                    trustedOnly ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border), S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, trustedOnly ? "✓ Trusted" : "Trusted", fSmall, tr, trustedOnly ? Theme.Accent : Theme.Sub, Ux.C);

                // Group dropdown pill
                bool groupActive = !string.Equals(groupFilter, NyaaClient.GroupAll, StringComparison.OrdinalIgnoreCase);
                DrawDropPill(g, hits["group"], "Group: " + groupFilter, hoverKey == "group", groupActive);

                // Sort dropdown pill
                DrawDropPill(g, hits["sort"], "Sort: " + SortLabel, hoverKey == "sort", false);

                // Slim summary line: result count + combined total seeds
                if (!summaryRect.IsEmpty)
                {
                    string countWord = shownItems.Count == 1 ? "1 result" : shownItems.Count.ToString("N0", CultureInfo.InvariantCulture) + " results";
                    string seedWord = totalSeeds.ToString("N0", CultureInfo.InvariantCulture) + " total seeds";
                    TextRenderer.DrawText(g, countWord + " · " + seedWord, fSmall, summaryRect, Theme.Dim, Ux.L);
                }

                // Results list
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
                            DrawResultRow(g, shownItems[i], row, rowTitleHeights[i], i == hoveredRow);
                    }
                    if (contentHeight > listArea.Height) sc.DrawBar(g);
                }
                g.ResetClip();
            }

            void DrawFilterPill(Graphics g, Rectangle r, string text, bool active, bool hover)
            {
                if (active) Theme.Fill(g, r, Theme.Accent, S(6));
                else if (hover) Theme.Fill(g, r, Theme.CardHi, S(6));
                TextRenderer.DrawText(g, text, fSmall, r, active ? Theme.Ink : Theme.Sub, Ux.C);
            }

            void DrawResultRow(Graphics g, NyaaItem item, Rectangle r, int titleH, bool hover)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                // Wrapped release title (up to 2 lines)
                var titleRect = new Rectangle(r.X + S(12), r.Y + S(10), Math.Max(S(60), r.Width - S(24)), titleH);
                TextRenderer.DrawText(g, item.Title ?? "", fTitle, titleRect, Theme.Text, TitleWrapFlags);

                // Metadata badge row
                int bx = r.X + S(12);
                int by = titleRect.Bottom + S(8);
                int bh = S(20);

                string age = NyaaClient.FormatAge(item.PubDateUtc);
                int ageW = string.IsNullOrEmpty(age) ? 0
                    : TextRenderer.MeasureText(age, fSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(10);
                int maxBadgeRight = r.Right - S(12) - ageW;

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
                {
                    string dlText = NyaaClient.FormatCompactCount(item.Downloads) + " done";
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, dlText, Theme.CardSoft, Theme.Sub);
                }

                if (item.Trusted)
                    bx = DrawBadge(g, bx, by, bh, maxBadgeRight, "✓ Trusted", Theme.AccentSoft, Theme.Accent);

                if (!string.IsNullOrEmpty(age))
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(bx, by, Math.Max(0, r.Right - S(12) - bx), bh), Theme.Dim, Ux.R);
            }

            int DrawBadge(Graphics g, int x, int y, int h, int maxRight, string text, Color bg, Color fg)
            {
                int tw = TextRenderer.MeasureText(text, fBadge, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                int w = tw + S(14);
                if (x + w > maxRight) return x;
                var rect = new Rectangle(x, y, w, h);
                Theme.Fill(g, rect, bg, S(5));
                TextRenderer.DrawText(g, text, fBadge, rect, fg, Ux.C);
                return x + w + S(6);
            }

            void DrawMagnetTab(Graphics g)
            {
                int pad = S(16);
                int cardY = S(68);
                var card = new Rectangle(pad, cardY, Math.Max(S(240), Width - pad * 2), S(150));
                Theme.Fill(g, card, Theme.Card, S(10));
                Theme.Stroke(g, new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1, card.Height - 1), Theme.Hairline, S(10), Math.Max(1, s));

                TextRenderer.DrawText(g, "Paste a magnet link or .torrent URL", fBody,
                    new Rectangle(card.X + S(16), card.Y + S(14), card.Width - S(32), S(22)), Theme.Sub, Ux.L);

                Theme.Fill(g, magnetInputRect, Theme.CardSoft, S(8));
                Color edge = magnetBox.Focused ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
                Theme.Stroke(g, new RectangleF(magnetInputRect.X + 0.5f, magnetInputRect.Y + 0.5f, magnetInputRect.Width - 1, magnetInputRect.Height - 1),
                    edge, S(8), Math.Max(1, magnetBox.Focused ? s * 1.4f : s));

                if (string.IsNullOrEmpty(magnetBox.Text) && !magnetBox.Focused)
                    TextRenderer.DrawText(g, "magnet:?xt=urn:btih:...", fBody,
                        new Rectangle(magnetInputRect.X + S(10), magnetInputRect.Y, magnetInputRect.Width - S(20), magnetInputRect.Height), Theme.Dim, Ux.L);

                DrawButton(g, hits["magnet:play"], "Play stream", true, hoverKey == "magnet:play", pressedKey == "magnet:play", !string.IsNullOrWhiteSpace(magnetBox.Text));
                DrawButton(g, hits["magnet:browse"], "Browse .torrent file...", false, hoverKey == "magnet:browse", pressedKey == "magnet:browse", true);
            }

            void DrawButton(Graphics g, Rectangle r, string text, bool primary, bool hover, bool pressed, bool enabled)
            {
                Color bg = !enabled ? Theme.CardSoft
                    : primary ? (hover ? Theme.AccentHover : Theme.Accent)
                    : pressed ? Theme.CardHover : hover ? Theme.CardHi : Theme.CardSoft;
                Theme.Fill(g, r, bg, S(8));
                if (!primary || !enabled)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1),
                        Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, text, fBold, r, !enabled ? Theme.Dim : primary ? Theme.Ink : Theme.Text, Ux.C);
            }

            int RowAt(Point p)
            {
                if (magnetTab || !listArea.Contains(p) || shownItems.Count == 0) return -1;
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
                if (!magnetTab && contentHeight > listArea.Height)
                    sc.Wheel(e.Delta, S(72));
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!magnetTab && sc.MouseMove(e)) { Cursor = Cursors.Default; return; }
                string hk = HitAt(e.Location);
                int row = RowAt(e.Location);
                Cursor = hk != null || row >= 0 ? Cursors.Hand : Cursors.Default;
                if (hk != hoverKey || row != hoveredRow)
                {
                    hoverKey = hk;
                    hoveredRow = row;
                    Invalidate();
                }
                string wantTip = row >= 0 && row < shownItems.Count && row < rowTruncated.Count && rowTruncated[row]
                    ? shownItems[row].Title
                    : null;
                if (wantTip != lastTipKey)
                {
                    lastTipKey = wantTip;
                    if (wantTip != null) tip.SetToolTip(this, wantTip);
                    else tip.SetToolTip(this, "");
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                sc.Leave();
                if (hoverKey != null || hoveredRow >= 0) { hoverKey = null; hoveredRow = -1; Invalidate(); }
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                sc.CaptureLost();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                if (!magnetTab && sc.MouseDown(e)) return;
                pressedKey = HitAt(e.Location);
                if (pressedKey != null) { Invalidate(); return; }
                if (!magnetTab && searchRect.Contains(e.Location)) { searchBox.Focus(); return; }
                if (magnetTab && magnetInputRect.Contains(e.Location)) { magnetBox.Focus(); return; }
                int row = RowAt(e.Location);
                if (row >= 0 && row < shownItems.Count)
                {
                    var item = shownItems[row];
                    string link = !string.IsNullOrEmpty(item.MagnetUri) ? item.MagnetUri : item.TorrentUrl;
                    f.PickAndClose(link);
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (!magnetTab && sc.MouseUp(e)) return;
                string pk = pressedKey;
                pressedKey = null;
                if (pk == null) return;
                Invalidate();
                if (HitAt(e.Location) != pk) return;
                switch (pk)
                {
                    case "tab:nyaa": SetTab(false); break;
                    case "tab:magnet": SetTab(true); break;
                    case "search:clear": searchBox.Text = ""; searchBox.Focus(); break;
                    case "cat:anime": if (category != NyaaCategory.AnimeEnglish) { category = NyaaCategory.AnimeEnglish; _ = RunSearchAsync(); } break;
                    case "cat:all": if (category != NyaaCategory.All) { category = NyaaCategory.All; _ = RunSearchAsync(); } break;
                    case "filter:trusted": trustedOnly = !trustedOnly; _ = RunSearchAsync(); break;
                    case "group": OpenGroupMenu(); break;
                    case "sort": OpenSortMenu(); break;
                    case "magnet:play": SubmitMagnet(); break;
                    case "magnet:browse": BrowseTorrent(); break;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    CancelPending();
                    debounce.Dispose();
                    tip.Dispose();
                    sc.Dispose();
                    fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fBadge?.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
