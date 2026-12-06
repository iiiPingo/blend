using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Seamless Dark/OLED Online Subtitle Browser for OpenSubtitles (zero-key), SubSource & SubDL (BYO API key).
    // Supports 2-step OpenSubtitles & SubSource title->subtitles flow, 1-step SubDL flow with title switcher,
    // inline season/episode filter pills, inline season-pack zip file picker, in-popup API key setup card, and 1-click primary/secondary attach.
    sealed class SubtitleSearchForm : Form
    {
        public const int DefaultWidth = 760, DefaultHeight = 560;
        public const int MinWidth = 600, MinHeight = 440;

        float s;
        readonly Settings st;
        readonly string videoPathOrName;
        readonly bool isStream;
        readonly View view;

        public event Action<string, string, bool> SubtitlePicked; // (path, friendlyLang, asSecondary)
        public event Action SettingsChanged;

        public SubtitleSearchForm(float scale, Settings settings, string currentVideoPathOrName, bool isStreamPlayback)
        {
            s = scale;
            st = settings;
            videoPathOrName = currentVideoPathOrName ?? "";
            isStream = isStreamPlayback;

            Text = "Browse online subtitles";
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

            var r = st.OnlineSubWindow;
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
            view.OnOpen();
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
                if (PopupMenu.IsOpen) { PopupMenu.CloseCurrent(); return true; }
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            PopupMenu.CloseCurrent();
            view.CancelInFlight();
            if (WindowState == FormWindowState.Normal && Width >= MinimumSize.Width && Height >= MinimumSize.Height)
            {
                st.OnlineSubWindow = Bounds;
                st.Save();
            }
            base.OnFormClosing(e);
        }

        void NotifyPicked(string finalPath, string langCode, bool asSecondary)
        {
            SubtitlePicked?.Invoke(finalPath, OnlineSubtitles.FriendlyLanguageName(langCode), asSecondary);
            Close();
        }

        // ---------------------------------------------------------------- custom-drawn Dark/OLED view
        enum ViewMode { Titles, Subtitles, ZipPicker }

        sealed class View : Control
        {
            readonly SubtitleSearchForm f;
            float s;
            Font fTitle, fBody, fBold, fSmall, fMeta, fBadge;
            readonly TextBox searchBox;
            readonly TextBox keyBox;
            readonly TextBox seasonBox;
            readonly TextBox episodeBox;
            readonly SmoothScroller sc;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

            OnlineSubProvider provider;
            OnlineSubLangFilter langFilter;
            bool hideHi, saveBeside, revealKey;
            float providerSlideT;
            int? seasonFilter, episodeFilter;
            bool syncingSeInputs;

            ViewMode mode = ViewMode.Subtitles;
            bool loading, downloading;
            string statusMessage = "";
            string errorMessage = "";
            OnlineSubTitleItem selectedTitle;
            string subDlTitleFilterId = "";

            List<OnlineSubTitleItem> titles = new List<OnlineSubTitleItem>();
            List<OnlineSubItem> subtitles = new List<OnlineSubItem>();
            List<OnlineSubItem> visibleSubs = new List<OnlineSubItem>();

            // Season-pack inline zip picker state
            OnlineSubItem zipPickerItem;
            string zipPickerPath;
            bool zipPickerSecondary;
            bool zipPickerForceSave;
            List<string> zipEntries = new List<string>();

            Rectangle listArea, scrollThumbRect, searchFieldRect, keyFieldRect, setupCardRect;
            Rectangle seasonFieldRect, episodeFieldRect;
            int contentH, hoverRow = -1, pressedRow = -1;
            string hoverKey, pressedKey;
            bool draggingScroll;
            int dragStartY;
            double dragStartScroll;

            CancellationTokenSource searchCts;
            CancellationTokenSource dlCts;

            public View(SubtitleSearchForm owner)
            {
                f = owner;
                s = owner.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Bg;

                // Default to OpenSubtitles when no keys are saved; otherwise remember last selected provider
                provider = OnlineSubtitles.ResolveDefaultProvider(f.st.OnlineSubProvider, f.st.SubSourceApiKey, f.st.SubDlApiKey);
                providerSlideT = ProviderIndex(provider);
                langFilter = OnlineSubtitles.ParseLangFilter(f.st.OnlineSubLang);
                hideHi = f.st.OnlineSubHideHi;
                saveBeside = !f.isStream && f.st.OnlineSubSaveBeside;
                mode = IsTwoStepProvider ? ViewMode.Titles : ViewMode.Subtitles;

                var meta = OnlineSubtitles.DetectVideoMeta(f.videoPathOrName);
                seasonFilter = meta.Season;
                episodeFilter = meta.Episode;

                BuildFonts();

                searchBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.FieldBottom,
                    ForeColor = Theme.Text,
                    Font = fBody,
                    Text = OnlineSubtitles.CleanTitleForSubSearch(f.videoPathOrName),
                });
                searchBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        _ = RunSearchAsync();
                    }
                };
                searchBox.GotFocus += (o, e) => Invalidate();
                searchBox.LostFocus += (o, e) => Invalidate();
                Controls.Add(searchBox);

                seasonBox = CreateSeTextBox(seasonFilter, isSeason: true);
                episodeBox = CreateSeTextBox(episodeFilter, isSeason: false);
                Controls.Add(seasonBox);
                Controls.Add(episodeBox);

                keyBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.FieldBottom,
                    ForeColor = Theme.Text,
                    Font = fBody,
                    UseSystemPasswordChar = true,
                    Visible = false,
                });
                keyBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        SaveEnteredApiKey();
                    }
                };
                keyBox.GotFocus += (o, e) => Invalidate();
                keyBox.LostFocus += (o, e) => Invalidate();
                Controls.Add(keyBox);

                sc = new SmoothScroller(this, () => Math.Max(0, contentH - listArea.Height)) { S = v => S(v), TopInset = () => listArea.Y };
            }

            void BuildFonts()
            {
                fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fMeta?.Dispose(); fBadge?.Dispose();
                fTitle = Theme.UiSemi(11.5f, s);
                fBody = Theme.Ui(9.5f, s);
                fBold = Theme.UiSemi(9.25f, s);
                fSmall = Theme.Ui(8.5f, s);
                fMeta = Theme.Ui(8f, s);
                fBadge = Theme.UiSemi(7.5f, s);
            }

            public void SetScale(float scale)
            {
                s = scale;
                BuildFonts();
                searchBox.Font = fBody;
                keyBox.Font = fBody;
                seasonBox.Font = fSmall;
                episodeBox.Font = fSmall;
                DoLayout();
                Invalidate();
            }

            int S(float v) => (int)Math.Round(v * s);

            static float ProviderIndex(OnlineSubProvider p) =>
                p == OnlineSubProvider.OpenSubtitles ? 0f : p == OnlineSubProvider.SubSource ? 1f : 2f;

            bool IsTwoStepProvider => provider == OnlineSubProvider.OpenSubtitles || provider == OnlineSubProvider.SubSource;

            string ActiveApiKey => provider == OnlineSubProvider.SubSource ? (f.st.SubSourceApiKey ?? "").Trim()
                : provider == OnlineSubProvider.SubDl ? (f.st.SubDlApiKey ?? "").Trim()
                : "";
            bool HasApiKey => provider == OnlineSubProvider.OpenSubtitles || ActiveApiKey.Length > 0;

            TextBox CreateSeTextBox(int? initial, bool isSeason)
            {
                var tb = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.CardSoft,
                    ForeColor = Theme.Text,
                    Font = fSmall,
                    MaxLength = 3,
                    TextAlign = HorizontalAlignment.Center,
                    Text = initial.HasValue ? initial.Value.ToString() : "",
                });
                tb.KeyPress += (o, e) =>
                {
                    if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
                };
                tb.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        CommitSeInputs(triggerRefresh: true);
                    }
                    else if (e.KeyCode == Keys.Up)
                    {
                        e.SuppressKeyPress = true;
                        NudgeSe(isSeason, +1);
                    }
                    else if (e.KeyCode == Keys.Down)
                    {
                        e.SuppressKeyPress = true;
                        NudgeSe(isSeason, -1);
                    }
                };
                tb.LostFocus += (o, e) => { CommitSeInputs(triggerRefresh: true); Invalidate(); };
                tb.GotFocus += (o, e) => Invalidate();
                return tb;
            }

            static int? ParsePositiveInt(string raw)
            {
                if (int.TryParse((raw ?? "").Trim(), out int n) && n > 0 && n <= 999) return n;
                return null;
            }

            void SyncSeTextBoxes()
            {
                syncingSeInputs = true;
                try
                {
                    seasonBox.Text = seasonFilter.HasValue ? seasonFilter.Value.ToString() : "";
                    episodeBox.Text = episodeFilter.HasValue ? episodeFilter.Value.ToString() : "";
                }
                finally { syncingSeInputs = false; }
            }

            void NudgeSe(bool isSeason, int delta)
            {
                if (isSeason)
                {
                    int cur = seasonFilter ?? 0;
                    int next = Math.Max(1, Math.Min(99, cur + delta));
                    seasonFilter = next;
                }
                else
                {
                    int cur = episodeFilter ?? 0;
                    int next = Math.Max(1, Math.Min(999, cur + delta));
                    episodeFilter = next;
                }
                SyncSeTextBoxes();
                OnSeFilterChanged();
            }

            void ClearSeFilter()
            {
                if (!seasonFilter.HasValue && !episodeFilter.HasValue) return;
                seasonFilter = null;
                episodeFilter = null;
                SyncSeTextBoxes();
                OnSeFilterChanged();
            }

            void CommitSeInputs(bool triggerRefresh)
            {
                if (syncingSeInputs) return;
                int? nextS = ParsePositiveInt(seasonBox.Text);
                int? nextE = ParsePositiveInt(episodeBox.Text);
                bool changed = nextS != seasonFilter || nextE != episodeFilter;
                seasonFilter = nextS;
                episodeFilter = nextE;
                SyncSeTextBoxes();
                if (changed && triggerRefresh) OnSeFilterChanged();
                else Invalidate();
            }

            void OnSeFilterChanged()
            {
                DoLayout();
                Invalidate();
                if (!HasApiKey) return;
                if (provider == OnlineSubProvider.OpenSubtitles && mode == ViewMode.Subtitles && selectedTitle != null && selectedTitle.Type == "Series")
                {
                    _ = LoadTitleSubtitlesAsync(selectedTitle);
                }
                else if (provider == OnlineSubProvider.SubDl && !string.IsNullOrWhiteSpace(searchBox.Text))
                {
                    _ = RunSearchAsync();
                }
                else if (provider == OnlineSubProvider.SubSource && mode == ViewMode.Subtitles)
                {
                    RebuildVisibleSubs();
                    sc.JumpTo(0);
                    Invalidate();
                }
            }

            public void OnOpen()
            {
                DoLayout();
                if (HasApiKey && !string.IsNullOrWhiteSpace(searchBox.Text))
                    _ = RunSearchAsync();
                else if (!HasApiKey)
                    keyBox.Focus();
                else
                    searchBox.Focus();
            }

            public void CancelInFlight()
            {
                try { searchCts?.Cancel(); searchCts?.Dispose(); } catch { }
                searchCts = null;
                try { dlCts?.Cancel(); dlCts?.Dispose(); } catch { }
                dlCts = null;
            }

            void SetProvider(OnlineSubProvider next)
            {
                if (provider == next) return;
                provider = next;
                f.st.OnlineSubProvider = OnlineSubtitles.ProviderKey(next);
                f.st.Save();
                Motion.To(this, "prov", providerSlideT, ProviderIndex(next), Motion.HoverMs,
                    v => { providerSlideT = v; Invalidate(); }, Motion.EaseOutQuint);

                CancelInFlight();
                loading = downloading = false;
                errorMessage = statusMessage = "";
                titles.Clear();
                subtitles.Clear();
                visibleSubs.Clear();
                selectedTitle = null;
                subDlTitleFilterId = "";
                zipEntries.Clear();
                mode = IsTwoStepProvider ? ViewMode.Titles : ViewMode.Subtitles;
                keyBox.Text = "";
                revealKey = false;
                keyBox.UseSystemPasswordChar = true;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();

                if (HasApiKey && !string.IsNullOrWhiteSpace(searchBox.Text))
                    _ = RunSearchAsync();
                else if (!HasApiKey)
                    keyBox.Focus();
            }

            void SetLangFilter(OnlineSubLangFilter next)
            {
                if (langFilter == next) return;
                langFilter = next;
                f.st.OnlineSubLang = OnlineSubtitles.LangFilterKey(next);
                f.st.Save();
                Invalidate();
                if (HasApiKey)
                {
                    if (IsTwoStepProvider && mode == ViewMode.Subtitles && selectedTitle != null)
                        _ = LoadTitleSubtitlesAsync(selectedTitle);
                    else if (!string.IsNullOrWhiteSpace(searchBox.Text))
                        _ = RunSearchAsync();
                }
            }

            void ToggleHideHi()
            {
                hideHi = !hideHi;
                f.st.OnlineSubHideHi = hideHi;
                f.st.Save();
                Invalidate();
                if (HasApiKey)
                {
                    if (IsTwoStepProvider && mode == ViewMode.Subtitles && selectedTitle != null)
                        _ = LoadTitleSubtitlesAsync(selectedTitle);
                    else if (!string.IsNullOrWhiteSpace(searchBox.Text))
                        _ = RunSearchAsync();
                }
            }

            void ToggleSaveBeside()
            {
                if (f.isStream) return;
                saveBeside = !saveBeside;
                f.st.OnlineSubSaveBeside = saveBeside;
                f.st.Save();
                Invalidate();
            }

            void SaveEnteredApiKey()
            {
                string key = (keyBox.Text ?? "").Trim();
                if (key.Length == 0) { errorMessage = "Paste your API key first."; Invalidate(); return; }
                if (provider == OnlineSubProvider.SubSource) f.st.SubSourceApiKey = key;
                else f.st.SubDlApiKey = key;
                f.st.Save();
                f.SettingsChanged?.Invoke();
                keyBox.Text = "";
                errorMessage = "";
                DoLayout();
                Invalidate();
                if (!string.IsNullOrWhiteSpace(searchBox.Text))
                    _ = RunSearchAsync();
                else
                    searchBox.Focus();
            }

            async Task RunSearchAsync()
            {
                CommitSeInputs(triggerRefresh: false);
                if (!HasApiKey) { DoLayout(); Invalidate(); return; }
                string q = (searchBox.Text ?? "").Trim();
                if (q.Length == 0) { errorMessage = "Type a title to search."; Invalidate(); return; }

                try { searchCts?.Cancel(); searchCts?.Dispose(); } catch { }
                var cts = new CancellationTokenSource();
                searchCts = cts;

                loading = true;
                errorMessage = "";
                statusMessage = "Searching...";
                selectedTitle = null;
                subDlTitleFilterId = "";
                zipEntries.Clear();
                mode = IsTwoStepProvider ? ViewMode.Titles : ViewMode.Subtitles;
                sc.JumpTo(0);
                DoLayout();
                Invalidate();

                OnlineSubSearchResult res;
                if (provider == OnlineSubProvider.OpenSubtitles)
                    res = await OnlineSubtitles.SearchOpenSubtitlesTitlesAsync(q, cts.Token);
                else if (provider == OnlineSubProvider.SubSource)
                    res = await OnlineSubtitles.SearchSubSourceTitlesAsync(q, ActiveApiKey, cts.Token);
                else
                    res = await OnlineSubtitles.SearchSubDlAsync(q, langFilter, hideHi, ActiveApiKey, cts.Token, seasonFilter, episodeFilter);

                if (cts.IsCancellationRequested || IsDisposed) return;
                loading = false;

                if (!res.Ok)
                {
                    titles.Clear();
                    subtitles.Clear();
                    visibleSubs.Clear();
                    errorMessage = string.IsNullOrEmpty(res.Error) ? "Search failed." : res.Error;
                    statusMessage = "";
                }
                else if (IsTwoStepProvider)
                {
                    titles = res.Titles;
                    subtitles.Clear();
                    visibleSubs.Clear();
                    statusMessage = titles.Count == 0 ? "No titles found for \"" + q + "\"." : "";
                }
                else
                {
                    titles = res.Titles;
                    subtitles = res.Subtitles;
                    RebuildVisibleSubs();
                    statusMessage = visibleSubs.Count == 0 ? "No subtitles found for \"" + q + "\"." : "";
                }

                DoLayout();
                Invalidate();
            }

            async Task LoadTitleSubtitlesAsync(OnlineSubTitleItem title)
            {
                if (title == null || !HasApiKey) return;
                CommitSeInputs(triggerRefresh: false);
                try { searchCts?.Cancel(); searchCts?.Dispose(); } catch { }
                var cts = new CancellationTokenSource();
                searchCts = cts;

                selectedTitle = title;
                mode = ViewMode.Subtitles;
                loading = true;
                errorMessage = "";
                statusMessage = "Loading subtitles...";
                subtitles.Clear();
                visibleSubs.Clear();
                sc.JumpTo(0);
                DoLayout();
                Invalidate();

                OnlineSubSearchResult res;
                if (provider == OnlineSubProvider.OpenSubtitles)
                {
                    bool isSeries = string.Equals(title.Type, "Series", StringComparison.OrdinalIgnoreCase);
                    res = await OnlineSubtitles.ListOpenSubtitlesAsync(title.Id, isSeries, seasonFilter, episodeFilter, langFilter, hideHi, cts.Token);
                }
                else
                {
                    res = await OnlineSubtitles.ListSubSourceSubtitlesAsync(title.Id, langFilter, hideHi, ActiveApiKey, cts.Token);
                }
                if (cts.IsCancellationRequested || IsDisposed) return;
                loading = false;

                if (!res.Ok)
                {
                    errorMessage = string.IsNullOrEmpty(res.Error) ? "Couldn't load subtitles." : res.Error;
                    statusMessage = "";
                }
                else
                {
                    subtitles = res.Subtitles;
                    RebuildVisibleSubs();
                    statusMessage = visibleSubs.Count == 0 ? "No subtitles found for this filter." : "";
                }

                DoLayout();
                Invalidate();
            }

            void RebuildVisibleSubs()
            {
                if (provider == OnlineSubProvider.SubDl && !string.IsNullOrEmpty(subDlTitleFilterId))
                    visibleSubs = subtitles.Where(x => string.Equals(x.TitleId, subDlTitleFilterId, StringComparison.OrdinalIgnoreCase)).ToList();
                else
                    visibleSubs = new List<OnlineSubItem>(subtitles);

                // Sort matching season/episode (for SubSource) and matching release tags first while preserving relative order
                visibleSubs = visibleSubs
                    .OrderByDescending(x => provider == OnlineSubProvider.SubSource && OnlineSubtitles.IsSeasonEpisodeMatch(x.ReleaseName, seasonFilter, episodeFilter))
                    .ThenByDescending(x => OnlineSubtitles.IsReleaseTagMatch(f.videoPathOrName, x.ReleaseName))
                    .ToList();
            }

            async Task DownloadAndAttachAsync(OnlineSubItem item, bool asSecondary, bool forceSaveBeside)
            {
                if (item == null || downloading) return;
                try { dlCts?.Cancel(); dlCts?.Dispose(); } catch { }
                var cts = new CancellationTokenSource();
                dlCts = cts;

                downloading = true;
                errorMessage = "";
                statusMessage = "Downloading subtitle...";
                Invalidate();

                var res = await OnlineSubtitles.DownloadAndExtractAsync(item, ActiveApiKey, f.videoPathOrName, cts.Token, episodeFilter);
                if (cts.IsCancellationRequested || IsDisposed) return;
                downloading = false;

                if (!res.Ok)
                {
                    errorMessage = string.IsNullOrEmpty(res.Error) ? "Download failed." : res.Error;
                    statusMessage = "";
                    Invalidate();
                    return;
                }

                if (res.AmbiguousEntries != null && res.AmbiguousEntries.Count > 0)
                {
                    // Season pack: show inline file picker inside this same window
                    zipPickerItem = item;
                    zipPickerPath = res.ZipTempPath;
                    zipPickerSecondary = asSecondary;
                    zipPickerForceSave = forceSaveBeside;
                    zipEntries = res.AmbiguousEntries;
                    mode = ViewMode.ZipPicker;
                    statusMessage = "";
                    sc.JumpTo(0);
                    DoLayout();
                    Invalidate();
                    return;
                }

                FinishWithExtractedFile(res.ExtractedPath, item.LangCode, asSecondary, forceSaveBeside);
            }

            void PickZipEntry(string entryName)
            {
                if (string.IsNullOrEmpty(zipPickerPath) || zipPickerItem == null) return;
                var res = OnlineSubtitles.ExtractSubtitleFromZip(zipPickerPath, OnlineSubtitles.TempDir, f.videoPathOrName, zipPickerItem.LangCode, entryName);
                if (!res.Ok || string.IsNullOrEmpty(res.ExtractedPath))
                {
                    errorMessage = res.Error ?? "Couldn't extract selected subtitle.";
                    Invalidate();
                    return;
                }
                FinishWithExtractedFile(res.ExtractedPath, zipPickerItem.LangCode, zipPickerSecondary, zipPickerForceSave);
            }

            void FinishWithExtractedFile(string extractedPath, string langCode, bool asSecondary, bool forceSaveBeside)
            {
                string finalPath = extractedPath;
                if (!f.isStream && (saveBeside || forceSaveBeside) && File.Exists(f.videoPathOrName))
                {
                    try
                    {
                        string dest = OnlineSubtitles.ResolveSaveBesidePath(f.videoPathOrName, langCode, Path.GetExtension(extractedPath));
                        if (!string.IsNullOrEmpty(dest))
                        {
                            File.Copy(extractedPath, dest, false);
                            finalPath = dest;
                        }
                    }
                    catch (Exception ex) { Log.Crash(ex); }
                }
                f.NotifyPicked(finalPath, langCode, asSecondary);
            }

            // ---------------------------------------------------------------- layout
            void DoLayout()
            {
                hits.Clear();
                int pad = S(16);
                int y = S(14);
                int fullW = Math.Max(S(240), Width - pad * 2);

                // Row 1: 3-Provider segmented pill (OpenSubtitles | SubSource | SubDL) + Search bar + Search button
                int segW = S(276), segH = S(32);
                var segRect = new Rectangle(pad, y, segW, segH);
                int w1 = segW / 3;
                int w2 = segW / 3;
                int w3 = segW - w1 - w2;
                hits["prov:opensubtitles"] = new Rectangle(segRect.X, segRect.Y, w1, segH);
                hits["prov:subsource"] = new Rectangle(segRect.X + w1, segRect.Y, w2, segH);
                hits["prov:subdl"] = new Rectangle(segRect.X + w1 + w2, segRect.Y, w3, segH);

                int btnW = S(72);
                int searchX = segRect.Right + S(10);
                int searchW = Math.Max(S(110), pad + fullW - searchX - btnW - S(8));
                searchFieldRect = new Rectangle(searchX, y, searchW, segH);
                hits["search:go"] = new Rectangle(searchFieldRect.Right + S(8), y, btnW, segH);

                // Position searchBox inside searchFieldRect
                int sbh = searchBox.PreferredHeight;
                searchBox.SetBounds(searchFieldRect.X + S(10), searchFieldRect.Y + (searchFieldRect.Height - sbh) / 2,
                    Math.Max(S(40), searchFieldRect.Width - S(20)), sbh);
                searchBox.Visible = true;

                // Row 2: Language pills + No HI + S/E filter pills + Save beside video (right)
                y += segH + S(10);
                int pillH = S(26);
                int px = pad;
                (string key, string lbl, int w)[] langPills =
                {
                    ("lang:ar,en", "AR + EN", S(62)),
                    ("lang:ar", "Arabic", S(54)),
                    ("lang:en", "English", S(56)),
                    ("lang:all", "All", S(36)),
                };
                foreach (var lp in langPills)
                {
                    hits[lp.key] = new Rectangle(px, y, lp.w, pillH);
                    px += lp.w + S(5);
                }
                px += S(3);
                hits["toggle:hi"] = new Rectangle(px, y, S(52), pillH);
                px += S(52) + S(8);

                // Compact editable S and E filter pills + quick clear x
                int seW = S(42);
                seasonFieldRect = new Rectangle(px, y, seW, pillH);
                px += seW + S(4);
                episodeFieldRect = new Rectangle(px, y, seW, pillH);
                px += seW + S(4);
                if (seasonFilter.HasValue || episodeFilter.HasValue)
                {
                    hits["se:clear"] = new Rectangle(px, y + S(3), S(20), pillH - S(6));
                    px += S(24);
                }

                int seBoxH = seasonBox.PreferredHeight;
                int seBoxY = y + (pillH - seBoxH) / 2;
                seasonBox.SetBounds(seasonFieldRect.X + S(15), seBoxY, Math.Max(S(16), seasonFieldRect.Width - S(19)), seBoxH);
                episodeBox.SetBounds(episodeFieldRect.X + S(15), seBoxY, Math.Max(S(16), episodeFieldRect.Width - S(19)), seBoxH);
                seasonBox.Visible = true;
                episodeBox.Visible = true;

                if (!f.isStream)
                {
                    int sbW = fullW < S(620) ? S(92) : S(124);
                    int sbX = Math.Max(px + S(4), pad + fullW - sbW);
                    if (sbX + sbW <= pad + fullW + S(2))
                        hits["toggle:save"] = new Rectangle(sbX, y, sbW, pillH);
                }

                y += pillH + S(10);

                // Optional sub-header row (Back pill for 2-step providers / ZipPicker, inline S/E stepper for OpenSubtitles series, or Title switcher for SubDL)
                bool showBack = HasApiKey && (mode == ViewMode.ZipPicker || (IsTwoStepProvider && mode == ViewMode.Subtitles && selectedTitle != null));
                bool showSwitcher = HasApiKey && provider == OnlineSubProvider.SubDl && mode == ViewMode.Subtitles && titles.Count > 1;
                bool showOsStepper = HasApiKey && provider == OnlineSubProvider.OpenSubtitles && mode == ViewMode.Subtitles && selectedTitle != null && selectedTitle.Type == "Series";
                if (showBack || showSwitcher)
                {
                    int subBarH = S(26);
                    if (showBack)
                    {
                        hits["nav:back"] = new Rectangle(pad, y, S(72), subBarH);
                        if (showOsStepper)
                        {
                            // Compact right-aligned S-/S+ and E-/E+ steppers
                            int stepBtnW = S(22), lblW = S(30);
                            int rightEdge = pad + fullW;
                            hits["step:e+"] = new Rectangle(rightEdge - stepBtnW, y, stepBtnW, subBarH);
                            rightEdge -= stepBtnW + lblW;
                            hits["step:e-"] = new Rectangle(rightEdge - stepBtnW, y, stepBtnW, subBarH);
                            rightEdge -= stepBtnW + S(8);
                            hits["step:s+"] = new Rectangle(rightEdge - stepBtnW, y, stepBtnW, subBarH);
                            rightEdge -= stepBtnW + lblW;
                            hits["step:s-"] = new Rectangle(rightEdge - stepBtnW, y, stepBtnW, subBarH);
                        }
                    }
                    else if (showSwitcher)
                    {
                        hits["subdl:title"] = new Rectangle(pad, y, Math.Min(fullW, S(280)), subBarH);
                    }
                    y += subBarH + S(8);
                }

                listArea = new Rectangle(pad, y, fullW, Math.Max(S(120), Height - y - S(14)));

                // API key setup card layout when no key is set
                if (!HasApiKey)
                {
                    int cw = Math.Min(S(440), listArea.Width - S(16));
                    int ch = S(210);
                    setupCardRect = new Rectangle(listArea.X + (listArea.Width - cw) / 2, listArea.Y + Math.Max(S(12), (listArea.Height - ch) / 2 - S(10)), cw, ch);
                    int innerX = setupCardRect.X + S(22);
                    int innerW = setupCardRect.Width - S(44);
                    hits["setup:link"] = new Rectangle(innerX, setupCardRect.Y + S(54), S(165), S(20));

                    int revW = S(58);
                    keyFieldRect = new Rectangle(innerX, setupCardRect.Y + S(92), innerW - revW - S(8), S(34));
                    hits["setup:reveal"] = new Rectangle(keyFieldRect.Right + S(8), keyFieldRect.Y, revW, S(34));
                    hits["setup:save"] = new Rectangle(innerX, setupCardRect.Bottom - S(52), S(112), S(34));

                    int kbh = keyBox.PreferredHeight;
                    keyBox.SetBounds(keyFieldRect.X + S(10), keyFieldRect.Y + (keyFieldRect.Height - kbh) / 2,
                        Math.Max(S(40), keyFieldRect.Width - S(20)), kbh);
                    keyBox.Visible = true;
                    contentH = 0;
                    sc.Fit();
                }
                else
                {
                    keyBox.Visible = false;
                    int rowCount = CurrentRowCount();
                    int rowH = CurrentRowHeight();
                    int gap = S(6);
                    contentH = rowCount > 0 ? rowCount * rowH + (rowCount - 1) * gap : 0;
                    sc.Fit();
                }
            }

            int CurrentRowCount()
            {
                if (mode == ViewMode.Titles) return titles.Count;
                if (mode == ViewMode.ZipPicker) return zipEntries.Count;
                return visibleSubs.Count;
            }

            int CurrentRowHeight()
            {
                if (mode == ViewMode.Titles) return S(54);
                if (mode == ViewMode.ZipPicker) return S(42);
                return S(66);
            }

            Rectangle RowRectAt(int index)
            {
                int rowH = CurrentRowHeight();
                int gap = S(6);
                int sbSpace = contentH > listArea.Height ? S(12) : 0;
                int y = listArea.Y + index * (rowH + gap) - sc.Value;
                return new Rectangle(listArea.X, y, listArea.Width - sbSpace, rowH);
            }

            int RowAtPoint(Point p)
            {
                if (!HasApiKey || !listArea.Contains(p)) return -1;
                int count = CurrentRowCount();
                int rowH = CurrentRowHeight();
                int gap = S(6);
                int relY = p.Y - listArea.Y + sc.Value;
                if (relY < 0) return -1;
                int idx = relY / (rowH + gap);
                if (idx < 0 || idx >= count) return -1;
                return RowRectAt(idx).Contains(p) ? idx : -1;
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                DoLayout();
            }

            // ---------------------------------------------------------------- paint
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Theme.Bg);

                DrawTopBar(g);
                DrawFilterRow(g);
                DrawSubHeader(g);

                if (!HasApiKey)
                {
                    DrawSetupCard(g);
                    return;
                }

                if (loading || downloading || !string.IsNullOrEmpty(errorMessage) || CurrentRowCount() == 0)
                {
                    DrawStateMessage(g);
                    return;
                }

                DrawResultsList(g);
            }

            void DrawTopBar(Graphics g)
            {
                var r0 = hits["prov:opensubtitles"];
                var r1 = hits["prov:subsource"];
                var r2 = hits["prov:subdl"];
                var seg = new RectangleF(r0.X, r0.Y, r2.Right - r0.X, r0.Height);
                float rad = seg.Height * 0.5f;
                Theme.Fill(g, seg, Theme.CardSoft, rad);
                Theme.Stroke(g, new RectangleF(seg.X + 0.5f, seg.Y + 0.5f, seg.Width - 1, seg.Height - 1), Theme.Border, rad, 1f);

                float pad = S(3);
                float pillW = (seg.Width - pad * 2) / 3f;
                float t = Math.Max(0f, Math.Min(2f, providerSlideT));
                float slideX = seg.X + pad + pillW * t;
                var ind = new RectangleF(slideX, seg.Y + pad, pillW, seg.Height - pad * 2);
                Surface.DrawPrimaryAccent(g, ind, ind.Height * 0.5f, 0f, 0f, s, specularRim: true);

                Color c0 = provider == OnlineSubProvider.OpenSubtitles ? Theme.Ink : (hoverKey == "prov:opensubtitles" ? Theme.Text : Theme.Sub);
                Color c1 = provider == OnlineSubProvider.SubSource ? Theme.Ink : (hoverKey == "prov:subsource" ? Theme.Text : Theme.Sub);
                Color c2 = provider == OnlineSubProvider.SubDl ? Theme.Ink : (hoverKey == "prov:subdl" ? Theme.Text : Theme.Sub);
                Surface.DrawText(g, "OpenSubtitles", fSmall, r0, c0, Ux.C);
                Surface.DrawText(g, "SubSource", fSmall, r1, c1, Ux.C);
                Surface.DrawText(g, "SubDL", fSmall, r2, c2, Ux.C);

                // Search input field
                Surface.DrawRecessedField(g, searchFieldRect, S(8), s, 0f, TextInputs.FocusAmount(searchBox));

                // Search button
                var goR = hits["search:go"];
                bool goHov = hoverKey == "search:go";
                bool goPrs = pressedKey == "search:go";
                Surface.DrawPrimaryAccent(g, goR, S(8), goHov ? 1f : 0f, goPrs ? 1f : 0f, s, specularRim: true);
                Surface.DrawText(g, "Search", fBold, goR, Theme.Ink, Ux.C);
            }

            void DrawFilterRow(Graphics g)
            {
                DrawFilterPill(g, "lang:ar,en", "AR + EN", langFilter == OnlineSubLangFilter.ArEn);
                DrawFilterPill(g, "lang:ar", "Arabic", langFilter == OnlineSubLangFilter.Arabic);
                DrawFilterPill(g, "lang:en", "English", langFilter == OnlineSubLangFilter.English);
                DrawFilterPill(g, "lang:all", "All", langFilter == OnlineSubLangFilter.All);
                DrawFilterPill(g, "toggle:hi", "No HI", hideHi);

                DrawSePill(g, seasonFieldRect, "S", seasonFilter.HasValue, seasonBox.Focused);
                DrawSePill(g, episodeFieldRect, "E", episodeFilter.HasValue, episodeBox.Focused);
                if (hits.TryGetValue("se:clear", out var clrR))
                {
                    bool hov = hoverKey == "se:clear";
                    Theme.Fill(g, clrR, hov ? Theme.CardHover : Theme.CardSoft, clrR.Height * 0.5f);
                    Surface.DrawText(g, "\u00D7", fSmall, clrR, hov ? Theme.Text : Theme.Sub, Ux.C);
                }

                if (!f.isStream && hits.TryGetValue("toggle:save", out var svR))
                {
                    string lbl = svR.Width < S(110) ? "Save beside" : "Save beside video";
                    DrawFilterPill(g, "toggle:save", lbl, saveBeside);
                }
            }

            void DrawSePill(Graphics g, Rectangle r, string prefix, bool active, bool focused)
            {
                float rad = r.Height * 0.5f;
                Theme.Fill(g, r, Theme.CardSoft, rad);
                Color rim = focused || active ? Theme.Accent : Theme.Border;
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), rim, rad, 1f);
                Surface.DrawText(g, prefix, fBadge, new RectangleF(r.X + S(5), r.Y, S(11), r.Height), active ? Theme.Accent : Theme.Dim, Ux.C);
            }

            void DrawFilterPill(Graphics g, string key, string label, bool active)
            {
                if (!hits.TryGetValue(key, out var r)) return;
                bool hov = hoverKey == key;
                float rad = r.Height * 0.5f;
                if (active)
                {
                    Theme.Fill(g, r, Theme.AccentSoft, rad);
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Accent, rad, 1f);
                    Surface.DrawText(g, label, fSmall, r, Theme.Text, Ux.C);
                }
                else
                {
                    Theme.Fill(g, r, hov ? Theme.CardHover : Theme.CardSoft, rad);
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Border, rad, 1f);
                    Surface.DrawText(g, label, fSmall, r, hov ? Theme.Text : Theme.Sub, Ux.C);
                }
            }

            void DrawSubHeader(Graphics g)
            {
                if (hits.TryGetValue("nav:back", out var backR))
                {
                    bool hov = hoverKey == "nav:back";
                    Theme.Fill(g, backR, hov ? Theme.CardHover : Theme.CardSoft, backR.Height * 0.5f);
                    Theme.Stroke(g, new RectangleF(backR.X + 0.5f, backR.Y + 0.5f, backR.Width - 1, backR.Height - 1), Theme.Border, backR.Height * 0.5f, 1f);
                    Surface.DrawText(g, "< Back", fSmall, backR, hov ? Theme.Text : Theme.Sub, Ux.C);

                    string heading = mode == ViewMode.ZipPicker
                        ? "Pick a subtitle file from the archive (" + zipEntries.Count + ")"
                        : (selectedTitle?.Title ?? "");
                    int headRight = hits.TryGetValue("step:s-", out var sMinR) ? sMinR.Left - S(10) : listArea.Right;
                    var hRect = new Rectangle(backR.Right + S(10), backR.Y, Math.Max(40, headRight - backR.Right - S(10)), backR.Height);
                    MixedText.Draw(g, heading, fBold, hRect, Theme.Text);

                    if (hits.TryGetValue("step:s-", out var smR) && hits.TryGetValue("step:s+", out var spR) &&
                        hits.TryGetValue("step:e-", out var emR) && hits.TryGetValue("step:e+", out var epR))
                    {
                        DrawStepperGroup(g, smR, spR, "step:s-", "step:s+", "S" + (seasonFilter ?? 1));
                        DrawStepperGroup(g, emR, epR, "step:e-", "step:e+", "E" + (episodeFilter ?? 1));
                    }
                }
                else if (hits.TryGetValue("subdl:title", out var swR))
                {
                    bool hov = hoverKey == "subdl:title";
                    Theme.Fill(g, swR, hov ? Theme.CardHover : Theme.CardSoft, swR.Height * 0.5f);
                    Theme.Stroke(g, new RectangleF(swR.X + 0.5f, swR.Y + 0.5f, swR.Width - 1, swR.Height - 1), Theme.Border, swR.Height * 0.5f, 1f);
                    string activeTitle = "All matched titles (" + titles.Count + ")";
                    if (!string.IsNullOrEmpty(subDlTitleFilterId))
                    {
                        var found = titles.FirstOrDefault(t => string.Equals(t.Id, subDlTitleFilterId, StringComparison.OrdinalIgnoreCase));
                        if (found != null) activeTitle = found.Title + (string.IsNullOrEmpty(found.Year) ? "" : " (" + found.Year + ")");
                    }
                    MixedText.Draw(g, activeTitle + "  \u25BE", fSmall, new Rectangle(swR.X + S(10), swR.Y, swR.Width - S(20), swR.Height), Theme.Text);
                }
            }

            void DrawStepperGroup(Graphics g, Rectangle minusR, Rectangle plusR, string minusKey, string plusKey, string centerText)
            {
                var full = new Rectangle(minusR.X, minusR.Y, plusR.Right - minusR.X, minusR.Height);
                float rad = full.Height * 0.5f;
                Theme.Fill(g, full, Theme.CardSoft, rad);
                Theme.Stroke(g, new RectangleF(full.X + 0.5f, full.Y + 0.5f, full.Width - 1, full.Height - 1), Theme.Border, rad, 1f);

                if (hoverKey == minusKey) Theme.Fill(g, minusR, Theme.CardHover, rad);
                if (hoverKey == plusKey) Theme.Fill(g, plusR, Theme.CardHover, rad);
                Surface.DrawText(g, "\u2212", fSmall, minusR, hoverKey == minusKey ? Theme.Text : Theme.Sub, Ux.C);
                Surface.DrawText(g, "+", fSmall, plusR, hoverKey == plusKey ? Theme.Text : Theme.Sub, Ux.C);
                var mid = new RectangleF(minusR.Right, full.Y, Math.Max(10, plusR.Left - minusR.Right), full.Height);
                Surface.DrawText(g, centerText, fBadge, mid, Theme.Text, Ux.C);
            }

            void DrawSetupCard(Graphics g)
            {
                float rad = S(12);
                Theme.Fill(g, setupCardRect, Theme.Card, rad);
                Theme.Stroke(g, new RectangleF(setupCardRect.X + 0.5f, setupCardRect.Y + 0.5f, setupCardRect.Width - 1, setupCardRect.Height - 1), Theme.Border, rad, 1f);

                bool isSubSource = provider == OnlineSubProvider.SubSource;
                string head = isSubSource ? "Connect SubSource" : "Connect SubDL";
                string site = isSubSource ? "https://subsource.net" : "https://subdl.com";
                int x = setupCardRect.X + S(22);
                int w = setupCardRect.Width - S(44);

                Surface.DrawText(g, head, fTitle, new RectangleF(x, setupCardRect.Y + S(18), w, S(24)), Theme.Text, Ux.L);
                Surface.DrawText(g, "Requires a free personal API key (saved locally on your PC):", fSmall, new RectangleF(x, setupCardRect.Y + S(40), w, S(18)), Theme.Sub, Ux.L);

                if (hits.TryGetValue("setup:link", out var linkR))
                    Surface.DrawText(g, site, fSmall, linkR, hoverKey == "setup:link" ? Theme.AccentHover : Theme.Accent, Ux.L);

                Surface.DrawRecessedField(g, keyFieldRect, S(8), s, 0f, TextInputs.FocusAmount(keyBox));

                if (hits.TryGetValue("setup:reveal", out var revR))
                {
                    bool hov = hoverKey == "setup:reveal";
                    Theme.Fill(g, revR, hov ? Theme.CardHover : Theme.CardSoft, S(8));
                    Theme.Stroke(g, new RectangleF(revR.X + 0.5f, revR.Y + 0.5f, revR.Width - 1, revR.Height - 1), Theme.Border, S(8), 1f);
                    Surface.DrawText(g, revealKey ? "Hide" : "Show", fSmall, revR, hov ? Theme.Text : Theme.Sub, Ux.C);
                }

                if (hits.TryGetValue("setup:save", out var saveR))
                {
                    Surface.DrawPrimaryAccent(g, saveR, S(8), hoverKey == "setup:save" ? 1f : 0f, pressedKey == "setup:save" ? 1f : 0f, s, specularRim: true);
                    Surface.DrawText(g, "Save key", fBold, saveR, Theme.Ink, Ux.C);
                }

                if (!string.IsNullOrEmpty(errorMessage))
                    Surface.DrawText(g, errorMessage, fSmall, new RectangleF(x + S(124), setupCardRect.Bottom - S(50), w - S(124), S(30)), Theme.Red, Ux.L);
            }

            void DrawStateMessage(Graphics g)
            {
                string msg = !string.IsNullOrEmpty(errorMessage) ? errorMessage
                    : !string.IsNullOrEmpty(statusMessage) ? statusMessage
                    : "Search by title to browse subtitles.";
                Color col = !string.IsNullOrEmpty(errorMessage) ? Theme.Red : Theme.Sub;
                Surface.DrawText(g, msg, fBody, listArea, col, Ux.C);
            }

            void DrawResultsList(Graphics g)
            {
                var prevClip = g.Clip;
                g.SetClip(listArea);

                int count = CurrentRowCount();
                float rad = S(9);
                for (int i = 0; i < count; i++)
                {
                    var r = RowRectAt(i);
                    if (r.Bottom < listArea.Top || r.Top > listArea.Bottom) continue;
                    bool hov = hoverRow == i;
                    bool prs = pressedRow == i;
                    Color bg = prs ? Theme.CardPress : hov ? Theme.CardHover : Theme.Card;
                    Theme.Fill(g, r, bg, rad);
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), hov ? Theme.BorderHover : Theme.Border, rad, 1f);

                    if (mode == ViewMode.Titles) DrawTitleRow(g, r, titles[i]);
                    else if (mode == ViewMode.ZipPicker) DrawZipRow(g, r, zipEntries[i]);
                    else DrawSubtitleRow(g, r, visibleSubs[i]);
                }

                g.Clip = prevClip;
                DrawScrollbar(g);
            }

            void DrawTitleRow(Graphics g, Rectangle r, OnlineSubTitleItem item)
            {
                int padX = S(12);
                int badgeW = S(58);
                var titleR = new Rectangle(r.X + padX, r.Y + S(8), Math.Max(40, r.Width - padX * 2 - badgeW - S(8)), S(20));
                MixedText.Draw(g, item.Title, fBold, titleR, Theme.Text);

                string sub = string.IsNullOrEmpty(item.Year) ? item.Type : item.Year + "  \u00B7  " + item.Type;
                Surface.DrawText(g, sub, fMeta, new RectangleF(r.X + padX, r.Y + S(30), titleR.Width, S(16)), Theme.Dim, Ux.L);

                var badgeR = new Rectangle(r.Right - padX - badgeW, r.Y + (r.Height - S(22)) / 2, badgeW, S(22));
                Theme.Fill(g, badgeR, Theme.CardSoft, badgeR.Height * 0.5f);
                Surface.DrawText(g, item.Type, fBadge, badgeR, Theme.Sub, Ux.C);
            }

            void DrawZipRow(Graphics g, Rectangle r, string entryName)
            {
                int padX = S(12);
                var nameR = new Rectangle(r.X + padX, r.Y, Math.Max(40, r.Width - padX * 2), r.Height);
                MixedText.Draw(g, Path.GetFileName(entryName), fBody, nameR, Theme.Text);
            }

            void DrawSubtitleRow(Graphics g, Rectangle r, OnlineSubItem item)
            {
                int padX = S(12);
                int rightX = r.Right - padX;

                // Right-side pills: Language badge (AR/EN), Match pill, HI pill
                int pillH = S(20);
                int pillY = r.Y + S(10);

                int langW = S(32);
                var langR = new Rectangle(rightX - langW, pillY, langW, pillH);
                Color langBg = item.LangCode == "ar" ? Theme.AccentSoft : Theme.CardSoft;
                Color langFg = item.LangCode == "ar" ? Theme.Text : Theme.Sub;
                Theme.Fill(g, langR, langBg, S(5));
                Surface.DrawText(g, item.LangLabel, fBadge, langR, langFg, Ux.C);
                rightX = langR.X - S(6);

                if (OnlineSubtitles.IsReleaseTagMatch(f.videoPathOrName, item.ReleaseName))
                {
                    int mW = S(48);
                    var mR = new Rectangle(rightX - mW, pillY, mW, pillH);
                    Theme.Fill(g, mR, Color.FromArgb(46, 95, 208, 104), S(5));
                    Surface.DrawText(g, "Match", fBadge, mR, Color.FromArgb(255, 130, 230, 140), Ux.C);
                    rightX = mR.X - S(6);
                }

                if (provider == OnlineSubProvider.SubSource && OnlineSubtitles.IsSeasonEpisodeMatch(item.ReleaseName, seasonFilter, episodeFilter))
                {
                    string epTag = seasonFilter.HasValue && episodeFilter.HasValue
                        ? "S" + seasonFilter.Value.ToString("00") + "E" + episodeFilter.Value.ToString("00")
                        : episodeFilter.HasValue ? "E" + episodeFilter.Value.ToString("00")
                        : "S" + seasonFilter.Value.ToString("00");
                    int epW = S(epTag.Length > 3 ? 48 : 34);
                    var epR = new Rectangle(rightX - epW, pillY, epW, pillH);
                    Theme.Fill(g, epR, Theme.AccentSoft, S(5));
                    Surface.DrawText(g, epTag, fBadge, epR, Theme.Text, Ux.C);
                    rightX = epR.X - S(6);
                }

                if (item.HearingImpaired)
                {
                    int hiW = S(26);
                    var hiR = new Rectangle(rightX - hiW, pillY, hiW, pillH);
                    Theme.Fill(g, hiR, Theme.CardSoft, S(5));
                    Surface.DrawText(g, "HI", fBadge, hiR, Theme.Dim, Ux.C);
                    rightX = hiR.X - S(6);
                }

                int textW = Math.Max(S(80), rightX - (r.X + padX));
                var relR = new Rectangle(r.X + padX, r.Y + S(8), textW, S(34));
                TextRenderer.DrawText(g, item.ReleaseName, fBold, relR, Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

                string meta = BuildMetaLine(item);
                if (meta.Length > 0)
                {
                    var metaR = new Rectangle(r.X + padX, r.Bottom - S(20), r.Width - padX * 2, S(16));
                    MixedText.Draw(g, meta, fMeta, metaR, Theme.Dim);
                }
            }

            static string BuildMetaLine(OnlineSubItem item)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(item.TitleName)) parts.Add(item.TitleName);
                if (!string.IsNullOrWhiteSpace(item.Author)) parts.Add(item.Author);
                if (!string.IsNullOrWhiteSpace(item.Comment)) parts.Add(item.Comment.Replace("\r", " ").Replace("\n", " ").Trim());
                return string.Join("  \u00B7  ", parts);
            }

            void DrawScrollbar(Graphics g)
            {
                scrollThumbRect = Rectangle.Empty;
                if (contentH <= listArea.Height) return;
                int barW = S(5);
                int barX = listArea.Right - barW - S(2);
                float ratio = (float)listArea.Height / contentH;
                int thumbH = Math.Max(S(28), (int)Math.Round(listArea.Height * ratio));
                int maxScroll = Math.Max(1, contentH - listArea.Height);
                int trackH = Math.Max(1, listArea.Height - thumbH);
                int thumbY = listArea.Y + (int)Math.Round((sc.Value / (double)maxScroll) * trackH);
                scrollThumbRect = new Rectangle(barX, thumbY, barW, thumbH);
                Theme.Fill(g, scrollThumbRect, draggingScroll ? Theme.Sub : Theme.BorderHover, barW * 0.5f);
            }

            // ---------------------------------------------------------------- mouse interaction
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                if (HasApiKey && contentH > listArea.Height)
                    sc.Wheel(e.Delta, S(48));
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (draggingScroll)
                {
                    int maxScroll = Math.Max(1, contentH - listArea.Height);
                    int trackH = Math.Max(1, listArea.Height - scrollThumbRect.Height);
                    double delta = (e.Y - dragStartY) / (double)trackH * maxScroll;
                    sc.JumpTo((int)Math.Round(dragStartScroll + delta));
                    Invalidate();
                    return;
                }

                string hk = null;
                foreach (var kv in hits)
                    if (kv.Value.Contains(e.Location)) { hk = kv.Key; break; }

                int hr = hk == null ? RowAtPoint(e.Location) : -1;
                Cursor = (hk != null || hr >= 0 || (!scrollThumbRect.IsEmpty && scrollThumbRect.Contains(e.Location)))
                    ? Cursors.Hand : Cursors.Default;

                if (hk != hoverKey || hr != hoverRow)
                {
                    hoverKey = hk;
                    hoverRow = hr;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverKey != null || hoverRow >= 0)
                {
                    hoverKey = null;
                    hoverRow = -1;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Right)
                {
                    if (HasApiKey && mode == ViewMode.Subtitles)
                    {
                        int rIdx = RowAtPoint(e.Location);
                        if (rIdx >= 0 && rIdx < visibleSubs.Count)
                            ShowSubtitleContextMenu(visibleSubs[rIdx], PointToScreen(e.Location));
                    }
                    return;
                }
                if (e.Button != MouseButtons.Left) return;

                if (!scrollThumbRect.IsEmpty && scrollThumbRect.Contains(e.Location))
                {
                    draggingScroll = true;
                    dragStartY = e.Y;
                    dragStartScroll = sc.Value;
                    Capture = true;
                    return;
                }

                foreach (var kv in hits)
                {
                    if (kv.Value.Contains(e.Location))
                    {
                        pressedKey = kv.Key;
                        Capture = true;
                        Invalidate();
                        return;
                    }
                }

                int row = RowAtPoint(e.Location);
                if (row >= 0)
                {
                    pressedRow = row;
                    Capture = true;
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (draggingScroll) { draggingScroll = false; Capture = false; Invalidate(); return; }
                string pk = pressedKey;
                int pr = pressedRow;
                pressedKey = null;
                pressedRow = -1;
                if (Capture) Capture = false;
                Invalidate();

                if (e.Button != MouseButtons.Left) return;
                if (pk != null && hits.TryGetValue(pk, out var rect) && rect.Contains(e.Location))
                {
                    HandleClick(pk, rect);
                    return;
                }
                if (pr >= 0 && RowAtPoint(e.Location) == pr)
                {
                    if (mode == ViewMode.Titles && pr < titles.Count)
                        _ = LoadTitleSubtitlesAsync(titles[pr]);
                    else if (mode == ViewMode.ZipPicker && pr < zipEntries.Count)
                        PickZipEntry(zipEntries[pr]);
                    else if (mode == ViewMode.Subtitles && pr < visibleSubs.Count)
                        _ = DownloadAndAttachAsync(visibleSubs[pr], asSecondary: false, forceSaveBeside: false);
                }
            }

            void HandleClick(string key, Rectangle rect)
            {
                switch (key)
                {
                    case "prov:opensubtitles": SetProvider(OnlineSubProvider.OpenSubtitles); break;
                    case "prov:subsource": SetProvider(OnlineSubProvider.SubSource); break;
                    case "prov:subdl": SetProvider(OnlineSubProvider.SubDl); break;
                    case "search:go": _ = RunSearchAsync(); break;
                    case "lang:ar,en": SetLangFilter(OnlineSubLangFilter.ArEn); break;
                    case "lang:ar": SetLangFilter(OnlineSubLangFilter.Arabic); break;
                    case "lang:en": SetLangFilter(OnlineSubLangFilter.English); break;
                    case "lang:all": SetLangFilter(OnlineSubLangFilter.All); break;
                    case "toggle:hi": ToggleHideHi(); break;
                    case "toggle:save": ToggleSaveBeside(); break;
                    case "se:clear": ClearSeFilter(); break;
                    case "step:s-": NudgeSe(true, -1); break;
                    case "step:s+": NudgeSe(true, +1); break;
                    case "step:e-": NudgeSe(false, -1); break;
                    case "step:e+": NudgeSe(false, +1); break;
                    case "setup:link":
                        try { Process.Start(new ProcessStartInfo(provider == OnlineSubProvider.SubSource ? "https://subsource.net" : "https://subdl.com") { UseShellExecute = true }); }
                        catch { }
                        break;
                    case "setup:reveal":
                        revealKey = !revealKey;
                        keyBox.UseSystemPasswordChar = !revealKey;
                        Invalidate();
                        break;
                    case "setup:save": SaveEnteredApiKey(); break;
                    case "nav:back":
                        if (mode == ViewMode.ZipPicker)
                        {
                            mode = ViewMode.Subtitles;
                            zipEntries.Clear();
                        }
                        else if (IsTwoStepProvider)
                        {
                            mode = ViewMode.Titles;
                            selectedTitle = null;
                        }
                        sc.JumpTo(0);
                        DoLayout();
                        Invalidate();
                        break;
                    case "subdl:title":
                        ShowTitleSwitcherMenu(rect);
                        break;
                }
            }

            void ShowTitleSwitcherMenu(Rectangle anchor)
            {
                var items = new List<PopupItem>
                {
                    new PopupItem
                    {
                        Text = "All matched titles",
                        Selected = string.IsNullOrEmpty(subDlTitleFilterId),
                        Click = () => { subDlTitleFilterId = ""; RebuildVisibleSubs(); sc.JumpTo(0); DoLayout(); Invalidate(); }
                    }
                };
                foreach (var t in titles)
                {
                    var capture = t;
                    string lbl = t.Title + (string.IsNullOrEmpty(t.Year) ? "" : " (" + t.Year + ")");
                    items.Add(new PopupItem
                    {
                        Text = lbl,
                        Selected = string.Equals(subDlTitleFilterId, capture.Id, StringComparison.OrdinalIgnoreCase),
                        Click = () => { subDlTitleFilterId = capture.Id; RebuildVisibleSubs(); sc.JumpTo(0); DoLayout(); Invalidate(); }
                    });
                }
                new PopupMenu(s, items, Math.Min(10, items.Count), S(280)).OpenAt(this, anchor, "subdl:title");
            }

            void ShowSubtitleContextMenu(OnlineSubItem item, Point screenPt)
            {
                PopupMenu.CloseCurrent();
                var items = new List<PopupItem>
                {
                    new PopupItem { Text = "Load subtitle", Click = () => _ = DownloadAndAttachAsync(item, asSecondary: false, forceSaveBeside: false) },
                    new PopupItem { Text = "Load as secondary subtitle", Click = () => _ = DownloadAndAttachAsync(item, asSecondary: true, forceSaveBeside: false) },
                };
                if (!f.isStream && File.Exists(f.videoPathOrName))
                    items.Add(new PopupItem { Text = "Load & save beside video", Click = () => _ = DownloadAndAttachAsync(item, asSecondary: false, forceSaveBeside: true) });

                var menu = new PopupMenu(s, items, items.Count, S(225));
                menu.OpenAt(this, new Rectangle(PointToClient(screenPt), new Size(1, 1)), "onlinesub");
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    CancelInFlight();
                    Motion.Cancel(this);
                    sc.Dispose();
                    fTitle?.Dispose(); fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fMeta?.Dispose(); fBadge?.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
