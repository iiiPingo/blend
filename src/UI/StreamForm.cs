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
        public const int DefaultWidth = 680, DefaultHeight = 500;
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
            MinimumSize = new Size(S(520), S(380));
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

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            MinimumSize = new Size(S(520), S(380));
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

            List<NyaaItem> rawItems = new List<NyaaItem>();
            List<NyaaItem> shownItems = new List<NyaaItem>();
            bool loading;
            string statusMessage = "Search anime releases or paste a magnet link";
            string hoverKey, pressedKey, lastTipKey;
            int hoveredRow = -1;
            CancellationTokenSource searchCts;
            Rectangle listArea, searchRect, clearRect, magnetInputRect;
            int contentHeight;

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
            int RowH => S(62);
            int RowGap => S(6);

            void BuildFonts()
            {
                var o1 = fTitle; var o2 = fBody; var o3 = fBold; var o4 = fSmall; var o5 = fBadge;
                fTitle = Theme.UiSemi(10f, s);
                fBody = Theme.Ui(9.75f, s);
                fBold = Theme.UiSemi(9.25f, s);
                fSmall = Theme.Ui(8.5f, s);
                fBadge = Theme.UiSemi(8f, s);
                o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
            }

            public void SetScale(float newScale)
            {
                s = newScale;
                BuildFonts();
                searchBox.Font = fBody;
                magnetBox.Font = fBody;
                DoLayout();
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
                rawItems = items != null ? items.ToList() : new List<NyaaItem>();
                ApplySort();
                loading = false;
                statusMessage = shownItems.Count == 0 ? "No results found" : null;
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

            void ApplySort()
            {
                shownItems = NyaaClient.Sort(rawItems, sort);
                sc.JumpTo(0);
            }

            async Task RunSearchAsync()
            {
                CancelPending();
                string q = (searchBox.Text ?? "").Trim();
                if (q.Length == 0)
                {
                    rawItems.Clear();
                    shownItems.Clear();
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
                    var items = await f.client.SearchAsync(f.st.EffectiveNyaaUrl, q, category, trustedOnly, cts.Token);
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    rawItems = items;
                    ApplySort();
                    loading = false;
                    statusMessage = shownItems.Count == 0 ? "No results for \"" + q + "\"" : null;
                    Invalidate();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || IsDisposed) return;
                    loading = false;
                    rawItems.Clear();
                    shownItems.Clear();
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
                    new PopupItem { Text = "Seeders", Selected = sort == NyaaSort.Seeders, Click = () => { sort = NyaaSort.Seeders; ApplySort(); Invalidate(); } },
                    new PopupItem { Text = "Newest", Selected = sort == NyaaSort.Newest, Click = () => { sort = NyaaSort.Newest; ApplySort(); Invalidate(); } },
                    new PopupItem { Text = "Size", Selected = sort == NyaaSort.Size, Click = () => { sort = NyaaSort.Size; ApplySort(); Invalidate(); } },
                };
                new PopupMenu(s, rows, 4, Math.Max(S(120), r.Width)).OpenAt(this, r, "sort");
            }

            string SortLabel => sort == NyaaSort.Newest ? "Newest" : sort == NyaaSort.Size ? "Size" : "Seeders";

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
                    hits["cat:anime"] = new Rectangle(cx, filterY, S(92), filterH);
                    cx += S(94);
                    hits["cat:all"] = new Rectangle(cx, filterY, S(46), filterH);
                    cx += S(58);
                    hits["filter:trusted"] = new Rectangle(cx, filterY, S(82), filterH);

                    int sortW = S(112);
                    hits["sort"] = new Rectangle(Width - pad - sortW, filterY, sortW, filterH);

                    int listTop = filterY + filterH + S(12);
                    listArea = new Rectangle(pad, listTop, Math.Max(S(200), Width - pad * 2), Math.Max(S(100), Height - listTop - pad));
                    contentHeight = shownItems.Count * (RowH + RowGap);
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
                    listArea = Rectangle.Empty;
                    contentHeight = 0;
                }
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                DoLayout();
                sc.Fit();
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

                // Sort dropdown pill
                var sr = hits["sort"];
                Theme.Fill(g, sr, hoverKey == "sort" ? Theme.CardHover : Theme.Card, S(8));
                Theme.Stroke(g, new RectangleF(sr.X + 0.5f, sr.Y + 0.5f, sr.Width - 1, sr.Height - 1),
                    Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                TextRenderer.DrawText(g, "Sort: " + SortLabel, fSmall, new Rectangle(sr.X + S(10), sr.Y, sr.Width - S(24), sr.Height), Theme.Text, Ux.L);
                using (var fGlyph = Theme.Icons(7f, s))
                    Theme.Glyph(g, "", fGlyph, new Rectangle(sr.Right - S(20), sr.Y, S(16), sr.Height), Theme.Sub);

                // Results list
                g.SetClip(listArea);
                if (shownItems.Count == 0)
                {
                    string msg = loading ? "Searching..." : (statusMessage ?? "No results found");
                    TextRenderer.DrawText(g, msg, fBody, listArea, Theme.Dim, Ux.C);
                }
                else
                {
                    int y = listArea.Y - sc.Value;
                    for (int i = 0; i < shownItems.Count; i++)
                    {
                        var row = new Rectangle(listArea.X, y, listArea.Width - (contentHeight > listArea.Height ? S(10) : 0), RowH);
                        if (row.Bottom >= listArea.Y && row.Top <= listArea.Bottom)
                            DrawResultRow(g, shownItems[i], row, i == hoveredRow);
                        y += RowH + RowGap;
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

            void DrawResultRow(Graphics g, NyaaItem item, Rectangle r, bool hover)
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(9));
                Color edge = hover ? Theme.Border : Theme.Hairline;
                if (edge != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), edge, S(9), Math.Max(1, s));

                // Line 1: crisp release title
                var titleRect = new Rectangle(r.X + S(12), r.Y + S(8), r.Width - S(24), S(22));
                TextRenderer.DrawText(g, item.Title, fTitle, titleRect, Theme.Text, Ux.L);

                // Line 2: metadata badges
                int bx = r.X + S(12);
                int by = r.Y + S(34);
                int bh = S(20);

                if (!string.IsNullOrEmpty(item.Resolution))
                    bx = DrawBadge(g, bx, by, bh, item.Resolution, Theme.AccentSoft, Theme.Accent);
                if (item.IsBatch)
                    bx = DrawBadge(g, bx, by, bh, "Batch", Theme.CardSoft, Theme.Sub);
                if (!string.IsNullOrEmpty(item.SizeText))
                    bx = DrawBadge(g, bx, by, bh, item.SizeText, Theme.CardSoft, Theme.Sub);

                string seedText = item.Seeders.ToString(CultureInfo.InvariantCulture) + (item.Seeders == 1 ? " seed" : " seeds");
                bx = DrawBadge(g, bx, by, bh, seedText, Color.FromArgb(30, SeedGreen), SeedGreen);

                if (item.Trusted)
                    bx = DrawBadge(g, bx, by, bh, "✓ Trusted", Theme.AccentSoft, Theme.Accent);

                string age = NyaaClient.FormatAge(item.PubDateUtc);
                if (!string.IsNullOrEmpty(age))
                    TextRenderer.DrawText(g, age, fSmall, new Rectangle(bx, by, Math.Max(0, r.Right - S(12) - bx), bh), Theme.Dim, Ux.R);
            }

            int DrawBadge(Graphics g, int x, int y, int h, string text, Color bg, Color fg)
            {
                int tw = TextRenderer.MeasureText(text, fBadge, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                int w = tw + S(14);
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
                int rel = p.Y - listArea.Y + sc.Value;
                int stride = RowH + RowGap;
                int idx = rel / stride;
                if (idx < 0 || idx >= shownItems.Count) return -1;
                if (rel - idx * stride > RowH) return -1;
                return idx;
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
                string hk = HitAt(e.Location);
                int row = RowAt(e.Location);
                Cursor = hk != null || row >= 0 ? Cursors.Hand : Cursors.Default;
                if (hk != hoverKey || row != hoveredRow)
                {
                    hoverKey = hk;
                    hoveredRow = row;
                    Invalidate();
                }
                string wantTip = row >= 0 && row < shownItems.Count ? shownItems[row].Title : null;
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
                if (hoverKey != null || hoveredRow >= 0) { hoverKey = null; hoveredRow = -1; Invalidate(); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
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
