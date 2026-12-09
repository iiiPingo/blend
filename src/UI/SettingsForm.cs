using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Settings: a sidebar of pages (General, Bar and controls, Playback, Subtitles, Shortcuts), each a stack of cards.
    // Everything applies and saves the moment it is picked. SettingsForm.Pages.cs says what is on each page.
    sealed partial class SettingsForm : Form
    {
        public const int FormWidth = 680, FormHeight = 580, SideWidth = 172;

        float s;
        readonly Settings st;
        readonly Func<bool> isRegistered;
        readonly Action<bool> setRegistered;
        readonly Action changed;
        readonly Action pictureChanged;      // the video follows a picture slider while it is dragged; the rest waits for release
        readonly Action audioChanged;        // audio EQ / balance sliders apply live while dragged
        readonly View view;
        string note;

        public Func<bool> TorrServerReady;
        public Func<bool> RemoveTorrServer;
        public Action PrepareForRestart;

        enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Error }
        UpdateState updateState = UpdateState.Idle;
        ReleaseInfo availableRelease;
        int updateProgress;
        string updateError;
        CancellationTokenSource updateCts;

        string stremioDraftUrl = "";
        string stremioStatus;
        bool stremioBusy;
        CancellationTokenSource stremioCts;
        public Func<string, CancellationToken, Task<StremioManifest>> ValidateStremioOverride { get; set; }
        public Action<string> OpenFolderOverride { get; set; }

        string rssDraftName = "";
        string rssDraftUrl = "";
        string rssStatus;
        int rssEditIndex = -1;

        string debridStatus;
        bool debridTesting;
        CancellationTokenSource debridCts;
        public Func<string, string, CancellationToken, Task<DebridResult<bool>>> ValidateDebridOverride { get; set; }

        string originalsStatusText = "No saved originals";
        int originalsVideoCount;
        bool originalsClearing;
        public OriginalsVault OriginalsVaultOverride { get; set; }
        public Action OriginalsCleared { get; set; }
        OriginalsVault ActiveOriginalsVault => OriginalsVaultOverride ?? new OriginalsVault();

        bool IsTorrReady()
        {
            if (TorrServerReady != null) return TorrServerReady();
            try { return System.IO.File.Exists(Paths.TorrServer) && new System.IO.FileInfo(Paths.TorrServer).Length > 1024 * 1024; }
            catch { return false; }
        }

        // an update the startup check already found: the Updates card opens on it
        public void OfferUpdate(ReleaseInfo info)
        {
            if (info == null) return;
            availableRelease = info;
            updateState = UpdateState.Available;
            view.Invalidate();
        }

        public Func<WhatsNewDialog, DialogResult> ShowWhatsNewOverride { get; set; }      // tests: no modal window

        void OpenWhatsNew()
        {
            if (availableRelease == null) return;
            DialogResult answer;
            using (var dlg = new WhatsNewDialog(s, availableRelease, Version, null) { TopMost = TopMost })
                answer = ShowWhatsNewOverride != null ? ShowWhatsNewOverride(dlg) : dlg.ShowDialog(this);
            if (answer == DialogResult.OK) _ = DownloadAndApplyUpdateAsync();      // progress shows on the Updates card
        }

        public SettingsForm(float scale, Settings settings, Func<bool> isRegistered, Action<bool> setRegistered, Action changed, Action pictureChanged = null, Action audioChanged = null)
        {
            this.pictureChanged = pictureChanged ?? changed;
            this.audioChanged = audioChanged ?? changed;
            s = scale;
            st = settings;
            this.isRegistered = isRegistered;
            this.setRegistered = setRegistered;
            this.changed = changed;
            Text = "Blend settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(FormWidth), S(FormHeight));
            KeyPreview = true;
            view = new View(this) { Dock = DockStyle.Fill };
            Controls.Add(view);
        }

        int S(float v) => (int)Math.Round(v * s);

        // ---------------------------------------------------------------- what the tests (and pictures) use
        public IReadOnlyDictionary<string, Rectangle> Hits => view.Hits;
        public string Page { get => view.Page; set => view.Show_(value); }
        public string SearchQuery { get => view.SearchQuery; set => view.SetSearch(value); }
        public void ClearSearch() => view.SetSearch("");
        public int ContentHeight => view.ContentHeight;
        public string Listening => view.Listening;
        public string Warning => view.Warning;
        public void ScrollTo(int y) => view.ScrollTo(y);
        public void HoverForTest(string key) => view.HoverForTest(key);
        public float ScaleForTest => s;
        public string ActiveInputKeyForTest => view.ActiveInputKey;
        public Rectangle ActiveInputBoundsForTest => view.ActiveInputBounds;
        public bool ActiveInputVisibleForTest => view.ActiveInputVisible;
        public void SetActiveInputTextForTest(string text) => view.SetActiveInputText(text);
        public void CommitInputForTest() => view.CommitInputIfActive();

        public void SetUpdateAvailableForTest(string version, string releaseUrl = null, string zipUrl = null)
        {
            updateState = UpdateState.Available;
            availableRelease = new ReleaseInfo
            {
                TagName = version.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? version : "v" + version,
                VersionText = AppUpdater.CleanTagVersion(version),
                HtmlUrl = releaseUrl ?? AppUpdater.ReleasesPageUrl,
                ZipUrl = zipUrl ?? "https://example.com/Blend-" + AppUpdater.CleanTagVersion(version) + ".zip",
                AssetName = "Blend-" + AppUpdater.CleanTagVersion(version) + ".zip",
            };
            updateError = null;
            updateProgress = 0;
            view.Invalidate();
        }

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            PopupMenu.CloseCurrent();
            view.SetScale(s);
            ClientSize = new Size(S(FormWidth), S(FormHeight));
            view.RelayoutAfterScale();
        }

        public static string Version
        {
            get
            {
                var v = typeof(SettingsForm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                return string.IsNullOrEmpty(v) ? "" : v;
            }
        }

        public static string DisplayVersion => FormatDisplayVersion(Version);

        public static string FormatDisplayVersion(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            int dash = v.IndexOf('-');
            if (dash > 0)
            {
                string core = v.Substring(0, dash);
                string suffix = v.Substring(dash + 1);
                if (suffix.StartsWith("beta", StringComparison.OrdinalIgnoreCase))
                    return core + " BETA";
            }
            return v + " BETA";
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
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                var target = SizeFromClientSize(new Size(S(FormWidth), S(FormHeight)));
                SetBounds(suggested.X, suggested.Y, target.Width, target.Height);
                view.RelayoutAfterScale();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // while a shortcut is being picked every key belongs to it, Tab, arrows and Alt combos included
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (view.Listening != null) { CaptureKey(keyData); return true; }
            if (keyData == (Keys.Control | Keys.F)) { view.FocusSearch(); return true; }
            if (keyData == Keys.Escape)
            {
                if (!string.IsNullOrEmpty(view.SearchQuery)) { view.SetSearch(""); return true; }
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            view.StopListening();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _ = RefreshOriginalsStatusAsync();
        }

        async Task RefreshOriginalsStatusAsync()
        {
            try
            {
                var vault = ActiveOriginalsVault;
                var stats = await Task.Run(() => vault.GetStats());
                if (IsDisposed) return;
                originalsVideoCount = stats.VideoCount;
                originalsStatusText = stats.DisplayText();
                view.Invalidate();
            }
            catch
            {
                if (IsDisposed) return;
                originalsVideoCount = 0;
                originalsStatusText = "No saved originals";
                view.Invalidate();
            }
        }

        async Task ClearOriginalsAsync()
        {
            if (originalsClearing) return;
            originalsClearing = true;
            view.Invalidate();
            try
            {
                var vault = ActiveOriginalsVault;
                await Task.Run(() => vault.ClearAll());
                if (IsDisposed) return;
                originalsVideoCount = 0;
                originalsStatusText = "No saved originals";
                OriginalsCleared?.Invoke();
            }
            catch
            {
                await RefreshOriginalsStatusAsync();
            }
            finally
            {
                if (!IsDisposed)
                {
                    originalsClearing = false;
                    view.Invalidate();
                }
            }
        }

        async Task EnforceOriginalsCapAsync(int maxGb)
        {
            try
            {
                var vault = ActiveOriginalsVault;
                if (maxGb > 0) await Task.Run(() => vault.EnforceCap(maxGb));
                await RefreshOriginalsStatusAsync();
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            CancelUpdateWork();
        }

        void CancelUpdateWork()
        {
            var c = updateCts;
            updateCts = null;
            if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
            var sc = stremioCts;
            stremioCts = null;
            if (sc != null) { try { sc.Cancel(); } catch { } sc.Dispose(); }
            var dc = debridCts;
            debridCts = null;
            if (dc != null) { try { dc.Cancel(); } catch { } dc.Dispose(); }
        }

        async Task CheckForUpdatesAsync()
        {
            if (updateState == UpdateState.Checking || updateState == UpdateState.Downloading) return;
            CancelUpdateWork();
            var cts = new CancellationTokenSource();
            updateCts = cts;
            updateState = UpdateState.Checking;
            updateError = null;
            view.Invalidate();

            try
            {
                var info = await AppUpdater.CheckLatestAsync(Version, cts.Token);
                if (cts.IsCancellationRequested || IsDisposed) return;
                if (AppUpdater.IsNewer(Version, info.TagName))
                {
                    availableRelease = info;
                    updateState = UpdateState.Available;
                }
                else
                {
                    availableRelease = info;
                    updateState = UpdateState.UpToDate;
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested || IsDisposed) return;
                Log.Note("update check: " + ex.Message);
                updateState = UpdateState.Error;
                updateError = "Could not check for updates";
            }
            if (!IsDisposed) view.Invalidate();
        }

        async Task DownloadAndApplyUpdateAsync()
        {
            if (updateState == UpdateState.Downloading || availableRelease == null || string.IsNullOrEmpty(availableRelease.ZipUrl)) return;
            CancelUpdateWork();
            var cts = new CancellationTokenSource();
            updateCts = cts;
            updateState = UpdateState.Downloading;
            updateProgress = 0;
            updateError = null;
            view.Invalidate();

            var ui = SynchronizationContext.Current;
            try
            {
                await AppUpdater.DownloadAndApplyAsync(
                    availableRelease.ZipUrl,
                    Version,
                    pct => ui?.Post(_ => { if (!IsDisposed && updateState == UpdateState.Downloading) { updateProgress = pct; view.Invalidate(); } }, null),
                    () => ui?.Send(_ => { Log.Safe(() => PrepareForRestart?.Invoke()); }, null),
                    cts.Token);

                if (!IsDisposed)
                {
                    Close();
                    Application.Exit();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested || IsDisposed) return;
                Log.Crash(ex);
                updateState = UpdateState.Error;
                updateError = "Update failed. Previous version kept.";
                view.Invalidate();
            }
        }

        // a key pressed while listening: Esc cancels, Backspace clears, a taken key asks to be pressed again
        public void CaptureKey(Keys key) => view.Capture_(key);
        public void MouseDownForTest(MouseButtons b) => view.MouseDownForTest(b);

        // ---------------------------------------------------------------- what a click on a hit area does
        public void Press(string key)
        {
            if (key.StartsWith("nav:")) { view.Show_(key.Substring(4)); return; }
            if (key.StartsWith("theme:"))
            {
                Theme.SetMode(Theme.ParseMode(key.Substring(6)));
                st.Theme = Theme.ModeName(Theme.Mode);
                Applied();
            }
            else if (key == "accent:custom")
            {
                using (var dlg = new ColorPickerForm(s, Theme.Accent))
                {
                    dlg.TopMost = TopMost;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        var c = dlg.SelectedColor;
                        Theme.SetAccent(c);
                        st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                        Applied();
                    }
                }
            }
            else if (key.StartsWith("accent:"))
            {
                var c = Theme.Presets[int.Parse(key.Substring(7))];
                Theme.SetAccent(c);
                st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Applied();
            }
            else if (key == "search:clear") { view.SetSearch(""); return; }
            else if (key.StartsWith("zoomstep:"))
            {
                if (int.TryParse(key.Substring(9), out int zs)) { st.ZoomStep = zs; Applied(); }
            }
            else if (key.StartsWith("osdseconds:"))
            {
                if (double.TryParse(key.Substring(11), NumberStyles.Float, CultureInfo.InvariantCulture, out double osd)) { st.OsdSeconds = osd; Applied(); }
            }
            else if (key.StartsWith("originalsvaultmaxgb:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("originalsvaultmaxgb:".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int gb))
                {
                    st.OriginalsVaultMaxGb = Settings.ClampOriginalsVaultMaxGb(gb);
                    Applied();
                    _ = EnforceOriginalsCapAsync(st.OriginalsVaultMaxGb);
                }
            }
            else if (key == "originals:clear")
            {
                _ = ClearOriginalsAsync();
                return;
            }
            else if (key.StartsWith("anime4k:")) { st.Anime4K = Anime4K.Parse(key.Substring(8)); Applied(); }
            else if (key == "streamcache") OpenPicker(key, StreamCachePage());
            else if (key.StartsWith("streamcache:"))
            {
                if (int.TryParse(key.Substring(12), out int mb)) { st.StreamCacheMb = Settings.ClampStreamCacheMb(mb); Applied(); }
            }
            else if (key == "streamdownloaddir:change")
            {
                string picked = FolderPicker.Pick(this, "Pick stream download folder", st.EffectiveStreamDownloadDir);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    st.StreamDownloadDir = picked.Trim();
                    Applied();
                }
            }
            else if (key == "streamdownloaddir:open")
            {
                string dir = st.EffectiveStreamDownloadDir;
                if (OpenFolderOverride != null) OpenFolderOverride(dir);
                else
                {
                    Log.Safe(() =>
                    {
                        System.IO.Directory.CreateDirectory(dir);
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                    });
                }
            }
            else if (key == "libfolders:add")
            {
                string start = !string.IsNullOrWhiteSpace(st.LastFolder) ? st.LastFolder : st.EffectiveStreamDownloadDir;
                string picked = FolderPicker.Pick(this, "Link a library folder", start);
                if (!string.IsNullOrWhiteSpace(picked) && st.AddLibraryFolder(picked))
                    Applied();
            }
            else if (key.StartsWith("libfolders:remove:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("libfolders:remove:".Length), out int idx) &&
                    st.LibraryFolders != null && idx >= 0 && idx < st.LibraryFolders.Count)
                {
                    st.LibraryFolders.RemoveAt(idx);
                    Applied();
                }
            }
            else if (key == "streaming:remove")
            {
                if (IsTorrReady())
                {
                    if (RemoveTorrServer != null) RemoveTorrServer();
                    else new ToolInstaller(Paths.Tools).RemoveTorrServer();
                    view.Invalidate();
                }
            }
            else if (key == "rss:name" || key == "rss:url" || key == "streamtrackers" || key == "stremio:url" || key == "subsourceapikey" || key == "subdlapikey" || key == "debridapikey") view.FocusInput(key);
            else if (key == "subsourceapikey:toggle" || key == "subdlapikey:toggle" || key == "debridapikey:toggle") view.ToggleMaskedReveal(key.Substring(0, key.Length - ":toggle".Length));
            else if (key == "subsourceapikey:clear") { view.CommitInputIfActive(); st.SubSourceApiKey = ""; Applied(); }
            else if (key == "subdlapikey:clear") { view.CommitInputIfActive(); st.SubDlApiKey = ""; Applied(); }
            else if (key == "debridapikey:clear") { view.CommitInputIfActive(); st.DebridApiKey = ""; debridStatus = null; Applied(); }
            else if (key.StartsWith("debridprovider:", StringComparison.Ordinal))
            {
                st.DebridProvider = key.Substring("debridprovider:".Length);
                debridStatus = null;
                Applied();
            }
            else if (key.StartsWith("dohprovider:", StringComparison.Ordinal))
            {
                st.DohProvider = DohProviders.Normalize(key.Substring("dohprovider:".Length));
                Applied();
            }
            else if (key == "debrid:test") { view.CommitInputIfActive(); _ = TestDebridAsync(); }
            else if (key == "rss:save") { view.CommitInputIfActive(); SaveRssFeed(); }
            else if (key == "rss:cancel")
            {
                view.CommitInputIfActive();
                rssEditIndex = -1;
                rssDraftName = "";
                rssDraftUrl = "";
                rssStatus = null;
                view.Invalidate();
            }
            else if (key.StartsWith("rss:toggle:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("rss:toggle:".Length), out int idx) &&
                    st.RssFeeds != null && idx >= 0 && idx < st.RssFeeds.Count)
                {
                    st.RssFeeds[idx].Enabled = !st.RssFeeds[idx].Enabled;
                    st.NyaaUrl = st.EffectiveNyaaUrl;
                    Applied();
                }
            }
            else if (key.StartsWith("rss:edit:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("rss:edit:".Length), out int idx) &&
                    st.RssFeeds != null && idx >= 0 && idx < st.RssFeeds.Count)
                {
                    view.CommitInputIfActive();
                    rssEditIndex = idx;
                    rssDraftName = st.RssFeeds[idx].Name ?? "";
                    rssDraftUrl = st.RssFeeds[idx].Url ?? "";
                    rssStatus = null;
                    view.Invalidate();
                    view.FocusInput("rss:url");
                }
            }
            else if (key.StartsWith("rss:remove:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("rss:remove:".Length), out int idx) &&
                    st.RssFeeds != null && idx >= 0 && idx < st.RssFeeds.Count)
                {
                    st.RssFeeds.RemoveAt(idx);
                    if (rssEditIndex == idx) { rssEditIndex = -1; rssDraftName = ""; rssDraftUrl = ""; }
                    else if (rssEditIndex > idx) rssEditIndex--;
                    st.NyaaUrl = st.EffectiveNyaaUrl;
                    rssStatus = "Feed removed.";
                    Applied();
                }
            }
            else if (key == "stremio:add") { view.CommitInputIfActive(); _ = AddStremioAddonAsync(); }
            else if (key.StartsWith("stremio:remove:", StringComparison.Ordinal))
            {
                if (int.TryParse(key.Substring("stremio:remove:".Length), out int idx) &&
                    st.StremioAddons != null && idx >= 0 && idx < st.StremioAddons.Count)
                {
                    st.StremioAddons.RemoveAt(idx);
                    stremioStatus = "Addon removed.";
                    Applied();
                }
            }
            else if (key.StartsWith("watch:")) { st.Watch = TrackPicker.ParseMode(key.Substring(6)); Applied(); }
            else if (key.StartsWith("subcolor:")) { st.Subs.Color = Theme.Hex(Subtitles.TextColors[int.Parse(key.Substring(9))]); Applied(); }
            else if (key.StartsWith("key:")) view.Listen(key.Substring(4));
            else if (key.StartsWith("keyclear:")) { view.StopListening(); st.Shortcuts.Clear(key.Substring(9)); Applied(); }
            else if (key == "discordrpc" && !DiscordConfigured) PromptDiscordClientId();
            else if (PressAnime(key)) { }
            else if (Switches.TryGetValue(key, out var sw)) { sw.Set(!sw.Get()); Applied(); }
            else if (key == "audiolang" || key == "sublang") OpenPicker(key, LanguagePage(key));
            else if (key == "subfont") OpenPicker(key, FontPage());
            else if (key == "subreset") { st.Subs.Reset(); Applied(); }
            else if (key == "picturereset") { if (!PictureAdjust.IsDefault(st)) { PictureAdjust.Reset(st); Applied(); } }
            else if (key.StartsWith("dialogueboost:", StringComparison.Ordinal)) { st.DialogueBoost = AudioFx.ParseDialogue(key.Substring("dialogueboost:".Length)); Applied(); }
            else if (key.StartsWith("eqpreset:", StringComparison.Ordinal)) { AudioFx.ApplyPreset(st, AudioFx.ParsePreset(key.Substring("eqpreset:".Length))); Applied(); }
            else if (key.StartsWith("audiochannels:", StringComparison.Ordinal)) { st.AudioChannels = AudioFx.ParseOutput(key.Substring("audiochannels:".Length)); Applied(); }
            else if (key == "audioreset") { if (!AudioFx.IsDefault(st)) { AudioFx.Reset(st); Applied(); } }
            else if (key == "keysreset") { view.StopListening(); st.Shortcuts.Reset(); Applied(); }
            else if (key == "register") { setRegistered(true); note = "Done. Pick Blend for each type in Default apps."; view.Invalidate(); }
            else if (key == "unregister") { setRegistered(false); note = "Blend was removed from Open with and Default apps, and stays that way."; view.Invalidate(); }
            else if (key == "defaults") FileAssoc.OpenDefaultApps();
            else if (key == "update:check") _ = CheckForUpdatesAsync();
            else if (key == "update:download") _ = DownloadAndApplyUpdateAsync();
            else if (key == "update:whatsnew") OpenWhatsNew();
            else if (key == "update:notes")
            {
                string url = availableRelease?.HtmlUrl;
                if (!string.IsNullOrWhiteSpace(url))
                    Log.Safe(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
            }
        }

        bool GetSwitchValue(string key)
        {
            if (Switches.TryGetValue(key, out var sw)) return sw.Get();
            if (key != null && key.StartsWith("rss:toggle:", StringComparison.Ordinal) &&
                int.TryParse(key.Substring("rss:toggle:".Length), out int idx) &&
                st.RssFeeds != null && idx >= 0 && idx < st.RssFeeds.Count)
                return st.RssFeeds[idx].Enabled;
            return false;
        }

        void SaveRssFeed()
        {
            string url = (rssDraftUrl ?? "").Trim();
            if (!RssFeedSource.IsValidUrl(url))
            {
                rssStatus = "Enter a valid http:// or https:// RSS feed URL.";
                view.Invalidate();
                return;
            }
            string name = (rssDraftName ?? "").Trim();
            if (name.Length == 0) name = RssFeedSource.DefaultNameForUrl(url);
            if (st.RssFeeds == null) st.RssFeeds = new List<RssFeedSource>();

            if (rssEditIndex >= 0 && rssEditIndex < st.RssFeeds.Count)
            {
                st.RssFeeds[rssEditIndex].Name = name;
                st.RssFeeds[rssEditIndex].Url = url;
                rssEditIndex = -1;
                rssStatus = "Feed updated.";
            }
            else
            {
                int existing = st.RssFeeds.FindIndex(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                {
                    st.RssFeeds[existing].Name = name;
                    st.RssFeeds[existing].Enabled = true;
                    rssStatus = "Feed updated.";
                }
                else
                {
                    st.RssFeeds.Add(new RssFeedSource { Name = name, Url = url, Enabled = true });
                    rssStatus = "Feed added.";
                }
            }
            rssDraftName = "";
            rssDraftUrl = "";
            st.NyaaUrl = st.EffectiveNyaaUrl;
            Applied();
        }

        async Task TestDebridAsync()
        {
            if (debridTesting) return;
            if (st.DebridProvider == "none" || string.IsNullOrWhiteSpace(st.DebridApiKey))
            {
                debridStatus = "Select a provider and paste your API key first.";
                view.Invalidate();
                return;
            }

            debridTesting = true;
            debridStatus = "Testing connection...";
            view.Invalidate();

            var prev = debridCts;
            debridCts = new CancellationTokenSource();
            if (prev != null) { try { prev.Cancel(); } catch { } prev.Dispose(); }
            var ct = debridCts.Token;

            try
            {
                DebridResult<bool> res;
                if (ValidateDebridOverride != null)
                {
                    res = await ValidateDebridOverride(st.DebridProvider, st.DebridApiKey, ct);
                }
                else
                {
                    using (var dc = new DebridClient())
                        res = await dc.TestConnectionAsync(st.DebridProvider, st.DebridApiKey, ct);
                }
                if (ct.IsCancellationRequested || IsDisposed) return;
                debridStatus = res.IsOk ? "Connected" : (res.Status == DebridStatus.InvalidApiKey ? "Invalid API key" : "Network error");
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (ct.IsCancellationRequested || IsDisposed) return;
                debridStatus = "Network error";
            }
            finally
            {
                if (!IsDisposed)
                {
                    debridTesting = false;
                    view.Invalidate();
                }
            }
        }

        async Task AddStremioAddonAsync()
        {
            if (stremioBusy) return;
            string raw = (stremioDraftUrl ?? "").Trim();
            if (raw.Length == 0)
            {
                stremioStatus = "Paste a Stremio addon manifest URL first.";
                view.Invalidate();
                return;
            }

            stremioBusy = true;
            stremioStatus = "Checking addon manifest...";
            view.Invalidate();

            var prev = stremioCts;
            stremioCts = new CancellationTokenSource();
            if (prev != null) { try { prev.Cancel(); } catch { } prev.Dispose(); }
            var ct = stremioCts.Token;

            try
            {
                StremioManifest manifest;
                if (ValidateStremioOverride != null)
                {
                    manifest = await ValidateStremioOverride(raw, ct);
                }
                else
                {
                    using (var sc = new StremioClient())
                        manifest = await sc.ValidateAddonAsync(raw, ct);
                }
                if (ct.IsCancellationRequested || IsDisposed) return;

                if (manifest == null || string.IsNullOrWhiteSpace(manifest.BaseUrl))
                {
                    stremioStatus = "That URL didn't return a valid Stremio manifest.json.";
                }
                else
                {
                    if (st.StremioAddons == null) st.StremioAddons = new List<string>();
                    if (!st.StremioAddons.Any(u => string.Equals(u, manifest.BaseUrl, StringComparison.OrdinalIgnoreCase)))
                        st.StremioAddons.Add(manifest.BaseUrl);
                    stremioDraftUrl = "";
                    stremioStatus = "Added " + manifest.Name + ".";
                    Applied();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested || IsDisposed) return;
                stremioStatus = ex.Message;
            }
            finally
            {
                if (!IsDisposed)
                {
                    stremioBusy = false;
                    view.Invalidate();
                }
            }
        }

        public List<PopupItem> StreamCachePage()
        {
            return Settings.StreamCachePresets.Select(mb => new PopupItem
            {
                Text = mb == Settings.DefaultStreamCacheMb
                    ? Settings.FormatStreamCache(mb) + " (default)"
                    : Settings.FormatStreamCache(mb),
                Selected = st.StreamCacheMb == mb,
                Click = () => { st.StreamCacheMb = mb; Applied(); },
            }).ToList();
        }

        public List<PopupItem> LanguagePage(string key)
        {
            string now = key == "audiolang" ? st.AudioLang : st.SubLang;
            return Languages.All.Select(l => new PopupItem
            {
                Text = l.Key,
                Selected = l.Value.Equals(now, StringComparison.OrdinalIgnoreCase),
                Click = () => { if (key == "audiolang") st.AudioLang = l.Value; else st.SubLang = l.Value; Applied(); },
            }).ToList();
        }

        public List<PopupItem> FontPage()
        {
            PopupItem Row(string name, string value) => new PopupItem
            {
                Text = name, Selected = st.Subs.Font.Equals(value, StringComparison.OrdinalIgnoreCase),
                Click = () => { st.Subs.Font = value; Applied(); },
            };
            return new[] { Row("Default", SubtitleStyle.DefaultFont) }.Concat(Subtitles.FontNames().Select(n => Row(n, n))).ToList();
        }

        void OpenPicker(string key, List<PopupItem> rows)
        {
            if (!view.Hits.TryGetValue(key, out var r) || PopupMenu.ShouldSwallowTrigger(view, key)) return;
            new PopupMenu(s, rows, 10, r.Width).OpenAt(view, r, key);
        }

        // a slider's value (the tests set them this way too); save: false while it is still being dragged
        public void SetValue(string key, double value, bool save = true)
        {
            if (!Sliders.TryGetValue(key, out var sl)) return;
            value = Math.Round(value / sl.Step) * sl.Step;
            value = Math.Max(sl.Min, Math.Min(sl.Max, value));
            bool differs = Math.Abs(value - sl.Get()) > 1e-9;
            if (differs) sl.Set(value);
            if (sl.Centred && !save) { if (differs) { if (sl.LiveApply != null) sl.LiveApply(); else pictureChanged?.Invoke(); view.Invalidate(); } return; }
            if (differs || save) Applied(save);
        }

        void Applied(bool save = true)
        {
            st.Clamp();
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            if (save) st.Save();
            changed?.Invoke();
            view.SyncSearchTheme();
            view.Invalidate();
        }

        // ---------------------------------------------------------------- the surface: sidebar, cards, input
        sealed class View : Control
        {
            const int HeaderHeight = 56;
            readonly SettingsForm f;
            float s;
            readonly SmoothScroller sc;
            readonly TextBox searchBox;
            readonly TextBox inputBox;
            string activeInputKey;
            Action<string> activeInputSetter;
            readonly HashSet<string> revealedMasked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void ToggleMaskedReveal(string key)
            {
                if (revealedMasked.Contains(key)) revealedMasked.Remove(key);
                else revealedMasked.Add(key);
                if (string.Equals(activeInputKey, key, StringComparison.OrdinalIgnoreCase) && inputBox != null)
                    inputBox.UseSystemPasswordChar = !revealedMasked.Contains(key);
                Invalidate();
            }
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
            readonly List<Placed> placed = new List<Placed>();
            readonly List<Rectangle> cards = new List<Rectangle>();
            readonly List<Group> shown = new List<Group>();
            Font fTitle, fHead, fBody, fSmall, fBold, fGlyph, fNav;
            string hover, pressed, drag, listening, warning, searchQuery = "";
            readonly Dictionary<string, float> toggleT = new Dictionary<string, float>();
            readonly Dictionary<string, float> sliderHotT = new Dictionary<string, float>();
            readonly Dictionary<string, float> segX = new Dictionary<string, float>();
            readonly Dictionary<string, float> segW = new Dictionary<string, float>();
            float navIndY = -1f, navHoverY, navHoverAlpha;
            float rowHoverY, rowHoverH, rowHoverAlpha;
            float pageT = 1f;                                   // page switch: 0 -> 1 over ~170 ms (8px slide + fade)
            int hotCard = -1;
            string lastSwatchHot;
            readonly Dictionary<int, float> cardT = new Dictionary<int, float>();
            readonly Dictionary<string, float> swT = new Dictionary<string, float>();
            Rectangle searchRect, clearRect;
            Keys pending;
            int contentHeight;

            sealed class Placed { public Row Row; public Rectangle At; }

            public string Page = "general";
            public string SearchQuery => searchQuery;
            public string Listening => listening;
            public string Warning => warning;

            public View(SettingsForm form)
            {
                f = form;
                s = form.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BuildFonts();
                sc = new SmoothScroller(this, () => contentHeight - CardsArea.Height) { S = v => S(v), TopInset = () => CardsArea.Y + S(2) };
                searchBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.FieldBottom,
                    ForeColor = Theme.Text,
                    Font = fBody,
                    Visible = false,
                });
                searchBox.TextChanged += (o, e) =>
                {
                    string q = searchBox.Text ?? "";
                    if (q == searchQuery) return;
                    CommitInput();
                    searchQuery = q;
                    StopListening();
                    PopupMenu.CloseCurrent();
                    sc.JumpTo(0);
                    Invalidate();
                };
                searchBox.GotFocus += (o, e) => Invalidate();
                searchBox.LostFocus += (o, e) =>
                {
                    if (string.IsNullOrEmpty(searchBox.Text)) searchBox.Visible = false;
                    Invalidate();
                };
                Controls.Add(searchBox);

                inputBox = TextInputs.Enhance(new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.CardSoft,
                    ForeColor = Theme.Text,
                    Font = fSmall,
                    Visible = false,
                });
                inputBox.KeyDown += (o, e) =>
                {
                    if (e.KeyCode == Keys.Enter && (!inputBox.Multiline || e.Control)) { CommitInput(); e.SuppressKeyPress = true; }
                    else if (e.KeyCode == Keys.Escape) { CancelInput(); e.SuppressKeyPress = true; }
                };
                inputBox.LostFocus += (o, e) => CommitInput();
                Controls.Add(inputBox);
            }

            public string ActiveInputKey => activeInputKey;
            public Rectangle ActiveInputBounds => inputBox?.Bounds ?? Rectangle.Empty;
            public bool ActiveInputVisible => inputBox != null && inputBox.Visible;
            public void SetActiveInputText(string text) { if (activeInputKey != null && inputBox != null) inputBox.Text = text ?? ""; }

            public void FocusInput(string key)
            {
                if (activeInputKey != null && activeInputKey != key) CommitInput();
                DoLayout();
                var p = placed.FirstOrDefault(x => x.Row.Kind == RowKind.Input && x.Row.Key == key);
                if (p == null || !hits.TryGetValue(key, out var box)) return;
                var ca = CardsArea;
                if (box.Top < ca.Y)
                {
                    sc.JumpTo(sc.Value - (ca.Y - box.Top) - S(8));
                    DoLayout();
                    if (!hits.TryGetValue(key, out box)) return;
                }
                else if (box.Bottom > Height)
                {
                    sc.JumpTo(sc.Value + (box.Bottom - Height) + S(24));
                    DoLayout();
                    if (!hits.TryGetValue(key, out box)) return;
                }
                activeInputKey = key;
                activeInputSetter = p.Row.SetText;
                inputBox.BackColor = Theme.FieldBottom;
                inputBox.ForeColor = Theme.Text;
                inputBox.Font = fSmall;
                inputBox.Multiline = p.Row.Multiline;
                inputBox.AcceptsReturn = p.Row.Multiline;
                inputBox.WordWrap = p.Row.Multiline;
                inputBox.ScrollBars = p.Row.Multiline ? ScrollBars.None : ScrollBars.None;
                inputBox.UseSystemPasswordChar = !p.Row.Multiline && p.Row.Masked && !revealedMasked.Contains(key);
                string initVal = p.Row.Value?.Invoke() ?? "";
                inputBox.Text = p.Row.Multiline ? initVal.Replace("\r\n", "\n").Replace("\n", "\r\n") : initVal;
                PositionInputBox();
                inputBox.Visible = true;
                PositionInputBox();
                inputBox.Focus();
                if (!p.Row.Multiline) inputBox.SelectAll();
                else inputBox.SelectionStart = inputBox.TextLength;
                Invalidate();
            }

            void PositionInputBox()
            {
                if (activeInputKey == null || inputBox == null) return;
                if (!hits.TryGetValue(activeInputKey, out var box))
                {
                    inputBox.SetBounds(-10000, -10000, Math.Max(S(60), inputBox.Width), inputBox.PreferredHeight);
                    return;
                }
                int bx = box.X + S(10);
                int bw = Math.Max(S(60), box.Width - S(20));
                int bh, by;
                if (inputBox.Multiline)
                {
                    by = box.Y + S(6);
                    bh = Math.Max(S(24), box.Height - S(12));
                }
                else
                {
                    bh = inputBox.PreferredHeight;
                    by = box.Y + (box.Height - bh) / 2;
                }
                if (box.Top < CardsArea.Y || box.Bottom > Height)
                {
                    bx = -10000;
                    by = -10000;
                }
                if (inputBox.Left != bx || inputBox.Top != by || inputBox.Width != bw || inputBox.Height != bh)
                    inputBox.SetBounds(bx, by, bw, bh);
            }

            public void SyncInputBox() => PositionInputBox();

            public void CommitInputIfActive()
            {
                if (activeInputKey != null) CommitInput();
            }

            void CommitInput()
            {
                if (activeInputKey == null) return;
                var setter = activeInputSetter;
                string txt = inputBox.Text;
                activeInputKey = null;
                activeInputSetter = null;
                inputBox.Visible = false;
                setter?.Invoke(txt);
                Invalidate();
            }

            void CancelInput()
            {
                activeInputKey = null;
                activeInputSetter = null;
                inputBox.Visible = false;
                Invalidate();
            }

            public void SyncSearchTheme()
            {
                if (searchBox != null) { searchBox.BackColor = Theme.FieldBottom; searchBox.ForeColor = Theme.Text; }
                if (inputBox != null) { inputBox.BackColor = Theme.FieldBottom; inputBox.ForeColor = Theme.Text; }
            }

            public void FocusSearch()
            {
                PositionSearchBox();
                searchBox.Visible = true;
                searchBox.Focus();
                searchBox.SelectAll();
                Invalidate();
            }

            public void SetSearch(string query)
            {
                string q = query ?? "";
                CommitInput();
                searchQuery = q;
                if (searchBox.Text != q) searchBox.Text = q;
                searchBox.Visible = q.Length > 0 || searchBox.Focused;
                StopListening();
                PopupMenu.CloseCurrent();
                sc.JumpTo(0);
                DoLayout();
                Invalidate();
            }

            void PositionSearchBox()
            {
                var area = Content;
                searchRect = new Rectangle(area.X + S(16), S(12), area.Width - S(32), S(34));
                clearRect = new Rectangle(searchRect.Right - S(30), searchRect.Y + S(5), S(24), S(24));
                if (searchBox == null) return;
                int bh = searchBox.PreferredHeight;
                int bx = searchRect.X + S(32);
                int bw = Math.Max(S(60), searchRect.Width - S(66));
                int by = searchRect.Y + (searchRect.Height - bh) / 2;
                if (searchBox.Left != bx || searchBox.Top != by || searchBox.Width != bw || searchBox.Height != bh)
                    searchBox.SetBounds(bx, by, bw, bh);
            }

            void BuildFonts()
            {
                var oTitle = fTitle; var oHead = fHead; var oBody = fBody;
                var oSmall = fSmall; var oBold = fBold; var oGlyph = fGlyph; var oNav = fNav;
                fTitle = Theme.UiSemi(13f, s);
                fHead = Theme.UiSemi(10.5f, s);
                fBody = Theme.Ui(9.75f, s);
                fSmall = Theme.Ui(8.75f, s);
                fBold = Theme.UiSemi(9.5f, s);
                fGlyph = Theme.Icons(7.5f, s);
                fNav = Theme.UiSemi(9.75f, s);
                oTitle?.Dispose(); oHead?.Dispose(); oBody?.Dispose();
                oSmall?.Dispose(); oBold?.Dispose(); oGlyph?.Dispose(); oNav?.Dispose();
            }

            public void SetScale(float newScale)
            {
                if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
                s = newScale;
                BuildFonts();
                if (searchBox != null) searchBox.Font = fBody;
                if (inputBox != null) inputBox.Font = fSmall;
            }

            public void RelayoutAfterScale()
            {
                DoLayout();
                sc.Fit();
                Invalidate();
            }

            int S(float v) => (int)Math.Round(v * s);

            public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }
            public int ContentHeight { get { DoLayout(); return CardsArea.Y + contentHeight; } }

            public void Show_(string page)
            {
                if (!PageNames.Any(p => p.Key == page)) return;
                CommitInput();
                StopListening();
                PopupMenu.CloseCurrent();
                if (!string.IsNullOrEmpty(searchQuery))
                {
                    searchQuery = "";
                    if (searchBox.Text.Length > 0) searchBox.Text = "";
                    searchBox.Visible = false;
                }
                bool pageChanged = Page != page;
                Page = page;
                hover = null;
                hotCard = -1;
                cardT.Clear();
                sc.JumpTo(0);
                if (pageChanged)
                {
                    pageT = 0f;
                    Motion.To(this, "page", 0f, 1f, 170, v => { pageT = v; Invalidate(); }, Motion.EaseOut);
                }
                Invalidate();
            }

            public void ScrollTo(int y) { DoLayout(); sc.JumpTo(y); DoLayout(); Invalidate(); }
            public void HoverForTest(string key) { hover = key; Invalidate(); }

            // ------------------------------------------------------------ layout
            Rectangle Content => new Rectangle(S(SideWidth), 0, Math.Max(S(200), Width - S(SideWidth)), Height);
            Rectangle CardsArea => new Rectangle(S(SideWidth), S(HeaderHeight), Math.Max(S(200), Width - S(SideWidth)), Math.Max(S(100), Height - S(HeaderHeight)));

            int RowHeight(Row r, int width)
            {
                switch (r.Kind)
                {
                    case RowKind.Switch:
                        if (r.Hint == null) return S(40);
                        int hintH = TextRenderer.MeasureText(r.Hint, fSmall, new Size(Math.Max(S(80), width - S(92)), int.MaxValue), NoteFlags).Height;
                        return Math.Max(S(52), S(32) + hintH + S(6));
                    case RowKind.Segments:
                        if (r.Hint == null) return S(40);
                        int segW = S(r.SegmentWidth) * r.Options.Length;
                        int segHintW = Math.Max(S(80), width - S(44) - segW);
                        int segHintH = TextRenderer.MeasureText(r.Hint, fSmall, new Size(segHintW, int.MaxValue), NoteFlags).Height;
                        return Math.Max(S(52), S(32) + segHintH + S(6));
                    case RowKind.Accents: return S(40);
                    case RowKind.Pick:
                        if (r.Hint == null) return S(40);
                        int pickHintH = TextRenderer.MeasureText(r.Hint, fSmall, new Size(Math.Max(S(80), width - S(224)), int.MaxValue), NoteFlags).Height;
                        return Math.Max(S(54), S(32) + pickHintH + S(6));
                    case RowKind.Input:
                        if (r.Multiline) return r.Hint != null ? S(132) : S(112);
                        return r.Hint != null ? S(82) : S(64);
                    case RowKind.Folder: return r.Hint != null ? S(82) : S(64);
                    case RowKind.Slider: return S(52);
                    case RowKind.Swatches: return S(58);
                    case RowKind.Buttons: return S(44);
                    case RowKind.Shortcut: return S(34) + (listening == r.Key && warning != null ? NoteHeight(warning, width) : 0);
                    default: return r.Prominent ? NoteHeight(r.Value(), width, fBody) + S(10) : NoteHeight(r.Value(), width);
                }
            }

            int NoteHeight(string text, int width, Font font = null) =>
                TextRenderer.MeasureText(text ?? "", font ?? fSmall, new Size(Math.Max(S(80), width - S(32)), int.MaxValue), NoteFlags).Height + S(8);

            const TextFormatFlags NoteFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

            void DoLayout()
            {
                hits.Clear(); placed.Clear(); cards.Clear(); shown.Clear();
                for (int i = 0; i < PageNames.Length; i++) hits["nav:" + PageNames[i].Key] = new Rectangle(S(10), S(62) + i * S(38), S(SideWidth - 20), S(34));
                PositionSearchBox();
                bool searching = !string.IsNullOrWhiteSpace(searchQuery);
                if (!string.IsNullOrEmpty(searchQuery)) hits["search:clear"] = clearRect;
                var area = CardsArea;
                int x = area.X + S(16), w = area.Width - S(32), y = area.Y + S(2) - sc.Value;
                var groups = searching ? f.SearchGroups(searchQuery) : f.Groups(Page);
                foreach (var group in groups)
                {
                    int top = y;
                    y += group.Title != null ? S(36) : S(8);
                    foreach (var row in group.Rows)
                    {
                        int h = RowHeight(row, w);
                        var at = new Rectangle(x, y, w, h);
                        placed.Add(new Placed { Row = row, At = at });
                        Targets(row, at);
                        y += h;
                    }
                    y += S(8);
                    cards.Add(new Rectangle(x, top, w, y - top));
                    shown.Add(group);
                    y += S(12);
                }
                contentHeight = (y + sc.Value) - area.Y + S(4);
                PositionInputBox();
            }

            void Targets(Row r, Rectangle at)
            {
                switch (r.Kind)
                {
                    case RowKind.Switch: hits[r.Key] = new Rectangle(at.X + S(8), at.Y + S(1), at.Width - S(16), at.Height - S(2)); break;
                    case RowKind.Segments:
                    {
                        int each = S(r.SegmentWidth), px = at.Right - S(16) - each * r.Options.Length;
                        int py = at.Y + (at.Height - S(30)) / 2;
                        foreach (var o in r.Options) { hits[r.Key + ":" + o.Key] = new Rectangle(px, py, each, S(30)); px += each; }
                        break;
                    }
                    case RowKind.Pick: hits[r.Key] = new Rectangle(at.Right - S(16) - S(180), at.Y + (at.Height - S(30)) / 2, S(180), S(30)); break;
                    case RowKind.Input:
                    {
                        if (r.Masked)
                        {
                            int clrW = S(56), togW = S(56), gap = S(6);
                            int boxW = Math.Max(S(80), at.Width - S(32) - clrW - togW - gap * 2);
                            hits[r.Key] = new Rectangle(at.X + S(16), at.Y + S(26), boxW, S(32));
                            hits[r.Key + ":toggle"] = new Rectangle(at.X + S(16) + boxW + gap, at.Y + S(26), togW, S(32));
                            hits[r.Key + ":clear"] = new Rectangle(at.X + S(16) + boxW + gap + togW + gap, at.Y + S(26), clrW, S(32));
                        }
                        else if (r.Multiline)
                        {
                            hits[r.Key] = new Rectangle(at.X + S(16), at.Y + S(26), at.Width - S(32), S(82));
                        }
                        else
                        {
                            hits[r.Key] = new Rectangle(at.X + S(16), at.Y + S(26), at.Width - S(32), S(32));
                        }
                        break;
                    }
                    case RowKind.Folder:
                    {
                        int openW = TextRenderer.MeasureText("Open", fBold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(24);
                        int changeW = TextRenderer.MeasureText("Change", fBold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(24);
                        int by = at.Y + S(26), bh = S(32);
                        int openX = at.Right - S(16) - openW;
                        int changeX = openX - S(6) - changeW;
                        hits[r.Key + ":change"] = new Rectangle(changeX, by, changeW, bh);
                        hits[r.Key + ":open"] = new Rectangle(openX, by, openW, bh);
                        break;
                    }
                    case RowKind.Slider: hits[r.Key] = new Rectangle(at.X + S(10), at.Y + S(28), at.Width - S(20), S(20)); break;
                    case RowKind.Swatches:
                    case RowKind.Accents:
                    {
                        bool hasCustom = r.Kind == RowKind.Accents;
                        int total = r.Colors.Length + (hasCustom ? 1 : 0);
                        int d = S(hasCustom ? 24 : 26), left = at.X + S(16), span = at.Width - S(32) - d, top = at.Y + (hasCustom ? S(8) : S(26));
                        for (int i = 0; i < r.Colors.Length; i++) hits[r.Key + ":" + i] = new Rectangle(left + span * i / Math.Max(1, total - 1), top, d, d);
                        if (hasCustom) hits[r.Key + ":custom"] = new Rectangle(left + span, top, d, d);
                        break;
                    }
                    case RowKind.Buttons:
                    {
                        int px = at.X + S(16);
                        foreach (var b in r.Buttons)
                        {
                            int bw = TextRenderer.MeasureText(b.Text, fBold).Width + S(28);
                            hits[b.Key] = new Rectangle(px, at.Y + S(6), bw, S(32));
                            px += bw + S(8);
                        }
                        break;
                    }
                    case RowKind.Shortcut:
                    {
                        int x = at.Right - S(16) - S(190), y = at.Y + S(3), w = S(190), h = S(28);
                        if (listening != r.Key && !f.st.Shortcuts.IsUnassigned(r.Key))
                        {
                            int cw = S(24);
                            hits["key:" + r.Key] = new Rectangle(x, y, w - cw, h);
                            hits["keyclear:" + r.Key] = new Rectangle(x + w - cw, y, cw, h);
                        }
                        else
                        {
                            hits["key:" + r.Key] = new Rectangle(x, y, w, h);
                        }
                        break;
                    }
                }
            }

            // ------------------------------------------------------------ painting
            protected override void OnPaint(PaintEventArgs e)
            {
                DoLayout();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                var area = Content;
                var ca = CardsArea;
                g.SetClip(ca);
                bool searching = !string.IsNullOrWhiteSpace(searchQuery);
                if (searching && cards.Count == 0)
                {
                    TextRenderer.DrawText(g, "No settings match \"" + searchQuery.Trim() + "\"", fBody,
                        new Rectangle(ca.X + S(16), ca.Y + S(28), ca.Width - S(32), S(28)), Theme.Dim, Ux.C);
                }
                float slideY = S(8) * (1f - pageT);
                if (slideY > 0.1f) g.TranslateTransform(0, slideY);
                for (int i = 0; i < cards.Count; i++)
                {
                    var c = cards[i];
                    if (c.Bottom < ca.Y || c.Top > Height) continue;
                    float ch = cardT.TryGetValue(i, out var cardV) ? cardV : 0f;
                    Surface.DrawElevatedCard(g, RectangleF.Inflate(c, 0.8f * s * ch, 0.8f * s * ch), S(10), s, 0.55f * ch);                    if (shown[i].Title == null) continue;
                    TextRenderer.DrawText(g, shown[i].Title, fHead, new Rectangle(c.X + S(16), c.Y + S(8), c.Width - S(150), S(24)), Theme.Text, Ux.L);
                    if (shown[i].SectionLabel != null)
                    {
                        TextRenderer.DrawText(g, shown[i].SectionLabel, fSmall, new Rectangle(c.Right - S(146), c.Y + S(9), S(130), S(22)), Theme.Dim, Ux.R);
                        continue;
                    }
                    var badge = shown[i].Badge?.Invoke();
                    if (badge == null) continue;
                    var pill = new Rectangle(c.Right - S(16) - S(110), c.Y + S(10), S(110), S(22));
                    bool on = shown[i].BadgeActive != null ? shown[i].BadgeActive() : f.isRegistered();
                    Theme.Fill(g, pill, on ? Theme.AccentSoft : Theme.CardSoft, pill.Height / 2f);
                    TextRenderer.DrawText(g, badge, fSmall, pill, on ? Theme.Accent : Theme.Dim, Ux.C);
                }
                if (rowHoverAlpha > 0.01f && rowHoverH > 1f)
                {
                    var rhR = new RectangleF(ca.X + S(24), rowHoverY - sc.Value, ca.Width - S(48), rowHoverH);
                    Theme.Fill(g, rhR, Color.FromArgb((int)Math.Round(255 * rowHoverAlpha), Theme.CardHi), S(8));
                }
                foreach (var p in placed)
                    if (p.At.Bottom >= ca.Y && p.At.Top <= Height) DrawRow(g, p.Row, p.At);

                if (slideY > 0.1f) g.ResetTransform();
                if (pageT < 0.999f)
                    using (var fade = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1f - pageT)), Theme.Bg)))
                        g.FillRectangle(fade, ca);
                if (contentHeight > ca.Height) sc.DrawBar(g);
                g.ResetClip();

                // fixed search bar header above the cards
                using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, area.X, 0, area.Width, ca.Y);
                DrawSearchBar(g);

                // the sidebar
                using (var b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, 0, 0, area.X, Height);
                if (Theme.Hairline != Color.Empty)
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using (var pen = new Pen(Theme.Hairline)) g.DrawLine(pen, area.X - 1, 0, area.X - 1, Height);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                Logo.Draw(g, new RectangleF(S(16), S(16), S(28), S(28)));
                TextRenderer.DrawText(g, "Settings", fTitle, new Rectangle(S(54), S(16), area.X - S(58), S(28)), Theme.Text, Ux.L);
                // Smoothly sliding sidebar selection indicator & hover pill
                if (!searching && hits.TryGetValue("nav:" + Page, out var selNavR))
                {
                    if (navIndY < 0f) navIndY = selNavR.Y;
                    else if (Math.Abs(navIndY - selNavR.Y) > 0.5f)
                        Motion.SpringTo(this, "navInd", navIndY, selNavR.Y, v => { navIndY = v; Invalidate(); }, naturalFreq: 32f, dampingRatio: 0.86f, epsilon: 0.2f);
                    var indR = new RectangleF(selNavR.X, navIndY, selNavR.Width, selNavR.Height);
                    Theme.Fill(g, indR, Theme.AccentSoft, S(8));
                    Surface.DrawSpecularRim(g, indR, S(8), Color.FromArgb(44, 255, 255, 255), Color.FromArgb(8, 255, 255, 255), Math.Max(1f, 0.9f * s));
                    Theme.FillAccent(g, new RectangleF(indR.X, indR.Y + S(9), S(3), indR.Height - S(18)), S(1.5f), topHighlight: false);
                }
                if (navHoverAlpha > 0.01f && hits.TryGetValue("nav:" + PageNames[0].Key, out var anyNavR))
                {
                    var nhR = new RectangleF(anyNavR.X, navHoverY, anyNavR.Width, anyNavR.Height);
                    Theme.Fill(g, nhR, Color.FromArgb((int)Math.Round(255 * navHoverAlpha), Theme.CardHi), S(8));
                }
                foreach (var page in PageNames)
                {
                    var r = hits["nav:" + page.Key];
                    bool sel = !searching && Page == page.Key;
                    TextRenderer.DrawText(g, page.Value, fNav, new Rectangle(r.X + S(14), r.Y, r.Width - S(18), r.Height), sel ? Theme.Text : Theme.Sub, Ux.L);
                }
                TextRenderer.DrawText(g, "Blend " + DisplayVersion, fSmall, new Rectangle(0, Height - S(30), area.X, S(20)), Theme.Dim, Ux.C);
            }

            void DrawSearchBar(Graphics g)
            {
                bool focused = searchBox.Focused;
                float focusT = TextInputs.FocusAmount(searchBox);
                bool hasText = !string.IsNullOrEmpty(searchQuery);
                Surface.DrawRecessedField(g, searchRect, S(9), s, TextInputs.HoverAmount(searchBox), focusT);

                // vector magnifying glass icon
                float ix = searchRect.X + S(12), iy = searchRect.Y + searchRect.Height / 2f - S(6);
                using (var pen = new Pen(Motion.Lerp(Theme.Sub, Theme.Accent, focusT), Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawEllipse(pen, ix, iy, S(9.5f), S(9.5f));
                    g.DrawLine(pen, ix + S(8.2f), iy + S(8.2f), ix + S(12), iy + S(12));
                }

                if (!hasText && !focused)
                {
                    TextRenderer.DrawText(g, "Search settings...", fBody, new Rectangle(searchRect.X + S(32), searchRect.Y, searchRect.Width - S(96), searchRect.Height), Theme.Dim, Ux.L);
                    var hintRect = new Rectangle(searchRect.Right - S(58), searchRect.Y + S(6), S(48), S(22));
                    Theme.Fill(g, hintRect, Theme.CardSoft, S(6));
                    TextRenderer.DrawText(g, "Ctrl+F", fSmall, hintRect, Theme.Dim, Ux.C);
                }
                else if (hasText)
                {
                    if (hover == "search:clear") Theme.Fill(g, clearRect, Theme.CardHi, clearRect.Height / 2f);
                    float cx = clearRect.X + clearRect.Width / 2f, cy = clearRect.Y + clearRect.Height / 2f, r = S(3.8f);
                    using (var pen = new Pen(hover == "search:clear" ? Theme.Text : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
                        g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
                    }
                }
            }

            void DrawRow(Graphics g, Row r, Rectangle at)
            {
                var label = new Rectangle(at.X + S(16), at.Y, at.Width - S(32), at.Height);
                switch (r.Kind)
                {
                    case RowKind.Switch:
                    {
                        bool needsSetup = r.Key == "discordrpc" && !f.DiscordConfigured;
                        bool off = r.Off != null && r.Off();
                        if (hover == r.Key && rowHoverAlpha <= 0.01f) Theme.Fill(g, hits[r.Key], Theme.CardHi, S(8));
                        int rightW = needsSetup ? S(110) : S(60);
                        var text = new Rectangle(label.X, at.Y + (r.Hint != null ? S(6) : 0), label.Width - rightW, r.Hint != null ? S(22) : at.Height);
                        TextRenderer.DrawText(g, r.Label, fBody, text, off ? Theme.Dim : needsSetup ? Theme.Sub : Theme.Text, Ux.L);
                        if (r.Hint != null) TextRenderer.DrawText(g, r.Hint, fSmall, new Rectangle(label.X, at.Y + S(28), label.Width - rightW, at.Height - S(30)), Theme.Dim, NoteFlags);
                        if (needsSetup)
                        {
                            var badge = new Rectangle(at.Right - S(16) - S(88), at.Y + (at.Height - S(22)) / 2, S(88), S(22));
                            Theme.Fill(g, badge, hover == r.Key ? Theme.AccentSoft : Theme.CardSoft, badge.Height / 2f);
                            TextRenderer.DrawText(g, "Needs setup", fSmall, badge, hover == r.Key ? Theme.Accent : Theme.Dim, Ux.C);
                        }
                        else
                        {
                            Pill(g, r.Key, new RectangleF(at.Right - S(56), at.Y + (at.Height - S(20)) / 2f, S(40), S(20)), f.GetSwitchValue(r.Key) && !off, off);
                        }
                        break;
                    }
                    case RowKind.Segments:
                    {
                        var all = r.Options.Select(o => hits[r.Key + ":" + o.Key]).Aggregate(Rectangle.Union);
                        int segTextW = Math.Max(S(60), all.X - label.X - S(10));
                        if (r.Hint != null)
                        {
                            TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y + S(6), segTextW, S(22)), Theme.Text, Ux.L);
                            TextRenderer.DrawText(g, r.Hint, fSmall, new Rectangle(label.X, at.Y + S(28), segTextW, at.Height - S(30)), Theme.Dim, NoteFlags);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y, segTextW, at.Height), Theme.Sub, Ux.L);
                        }
                        Theme.Fill(g, Rectangle.Inflate(all, S(2), S(2)), Theme.CardSoft, S(10));
                        string curVal = r.Value();
                        Rectangle activeBox = Rectangle.Empty;
                        foreach (var o in r.Options)
                        {
                            string key = r.Key + ":" + o.Key;
                            var box = hits[key];
                            if (curVal == o.Key) activeBox = box;
                            else if (hover == key) Theme.Fill(g, box, Theme.CardHi, S(8));
                        }
                        if (!activeBox.IsEmpty)
                        {
                            if (!segX.TryGetValue(r.Key, out float sx)) { sx = activeBox.X; segX[r.Key] = sx; }
                            if (!segW.TryGetValue(r.Key, out float sw)) { sw = activeBox.Width; segW[r.Key] = sw; }
                            if (Math.Abs(sx - activeBox.X) > 0.5f)
                                Motion.SpringTo(this, "segx:" + r.Key, sx, activeBox.X, v => { segX[r.Key] = v; Invalidate(); }, naturalFreq: 32f, dampingRatio: 0.86f, epsilon: 0.2f);
                            if (Math.Abs(sw - activeBox.Width) > 0.5f)
                                Motion.SpringTo(this, "segw:" + r.Key, sw, activeBox.Width, v => { segW[r.Key] = v; Invalidate(); }, naturalFreq: 32f, dampingRatio: 0.86f, epsilon: 0.2f);
                            Theme.FillAccent(g, new RectangleF(segX[r.Key], activeBox.Y, segW[r.Key], activeBox.Height), S(8), topHighlight: true);
                        }
                        foreach (var o in r.Options)
                        {
                            string key = r.Key + ":" + o.Key;
                            var box = hits[key];
                            bool on = curVal == o.Key;
                            TextRenderer.DrawText(g, o.Value, fBold, box, on ? Theme.Ink : Theme.Sub, Ux.C);
                        }
                        break;
                    }
                    case RowKind.Pick:
                    {
                        var box = hits[r.Key];
                        int textW = Math.Max(S(80), box.X - label.X - S(12));
                        if (r.Hint != null)
                        {
                            TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y + S(6), textW, S(22)), Theme.Text, Ux.L);
                            TextRenderer.DrawText(g, r.Hint, fSmall, new Rectangle(label.X, at.Y + S(28), textW, at.Height - S(30)), Theme.Dim, NoteFlags);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y, textW, at.Height), Theme.Sub, Ux.L);
                        }
                        Box(g, box, hover == r.Key ? Theme.CardHover : Theme.CardHi, S(8));
                        TextRenderer.DrawText(g, r.Value(), fBody, new Rectangle(box.X + S(12), box.Y, box.Width - S(40), box.Height), Theme.Text, Ux.L);
                        Theme.Glyph(g, "", fGlyph, new Rectangle(box.Right - S(28), box.Y, S(22), box.Height), Theme.Sub);
                        break;
                    }
                    case RowKind.Input:
                    {
                        TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y + S(2), label.Width, S(22)), Theme.Sub, Ux.L);
                        var box = hits[r.Key];
                        bool focused = activeInputKey == r.Key && inputBox.Visible;
                        float inpFocus = focused ? Math.Max(0.85f, TextInputs.FocusAmount(inputBox)) : 0f;
                        Surface.DrawRecessedField(g, box, S(8), s, hover == r.Key ? 1f : 0f, inpFocus);
                        if (!focused || inputBox.Left < -5000)
                        {
                            string rawVal = r.Value() ?? "";
                            if (r.Multiline)
                            {
                                string shownMulti = rawVal.Length == 0 ? "One udp:// or http(s):// tracker URL per line" : rawVal;
                                Color valCol = rawVal.Length == 0 ? Theme.Dim : Theme.Text;
                                TextRenderer.DrawText(g, shownMulti, fSmall, new Rectangle(box.X + S(10), box.Y + S(6), box.Width - S(20), box.Height - S(12)), valCol, NoteFlags);
                            }
                            else
                            {
                                string shownVal = r.Masked && rawVal.Length > 0 && !revealedMasked.Contains(r.Key)
                                    ? new string('\u2022', Math.Min(24, rawVal.Length))
                                    : rawVal;
                                Color valCol = rawVal.Length == 0 && r.Masked ? Theme.Dim : Theme.Text;
                                if (rawVal.Length == 0 && r.Masked) shownVal = "Paste API key";
                                TextRenderer.DrawText(g, shownVal, fSmall, new Rectangle(box.X + S(10), box.Y, box.Width - S(20), box.Height), valCol, Ux.L);
                            }
                        }
                        if (r.Masked)
                        {
                            string tk = r.Key + ":toggle", ck = r.Key + ":clear";
                            var tBox = hits[tk];
                            var cBox = hits[ck];
                            Box(g, tBox, hover == tk || pressed == tk ? Theme.CardHover : Theme.CardHi, S(7));
                            TextRenderer.DrawText(g, revealedMasked.Contains(r.Key) ? "Hide" : "Show", fSmall, tBox, Theme.Text, Ux.C);
                            Box(g, cBox, hover == ck || pressed == ck ? Theme.CardHover : Theme.CardSoft, S(7));
                            TextRenderer.DrawText(g, "Clear", fSmall, cBox, hover == ck ? Theme.Text : Theme.Sub, Ux.C);
                        }
                        if (r.Hint != null)
                            TextRenderer.DrawText(g, r.Hint, fSmall, new Rectangle(label.X, box.Bottom + S(4), label.Width, S(18)), Theme.Dim, Ux.L);
                        break;
                    }
                    case RowKind.Folder:
                    {
                        TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y + S(2), label.Width, S(22)), Theme.Text, Ux.L);
                        string ck = r.Key + ":change", ok = r.Key + ":open";
                        var cBox = hits[ck];
                        var oBox = hits[ok];
                        var pathBox = new Rectangle(at.X + S(16), cBox.Y, Math.Max(S(60), cBox.X - S(8) - (at.X + S(16))), cBox.Height);
                        Theme.Fill(g, pathBox, Theme.CardSoft, S(8));
                        Theme.Stroke(g, new RectangleF(pathBox.X + 0.5f, pathBox.Y + 0.5f, pathBox.Width - 1, pathBox.Height - 1),
                            Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
                        const TextFormatFlags PathFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                            TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
                        TextRenderer.DrawText(g, r.Value() ?? "", fSmall, new Rectangle(pathBox.X + S(10), pathBox.Y, Math.Max(0, pathBox.Width - S(20)), pathBox.Height), Theme.Sub, PathFlags);
                        Box(g, cBox, hover == ck || pressed == ck ? Theme.CardHover : Theme.CardHi, S(7));
                        TextRenderer.DrawText(g, "Change", fBold, cBox, Theme.Text, Ux.C);
                        Box(g, oBox, hover == ok || pressed == ok ? Theme.CardHover : Theme.CardSoft, S(7));
                        TextRenderer.DrawText(g, "Open", fBold, oBox, hover == ok ? Theme.Text : Theme.Sub, Ux.C);
                        if (r.Hint != null)
                            TextRenderer.DrawText(g, r.Hint, fSmall, new Rectangle(label.X, cBox.Bottom + S(4), label.Width, S(18)), Theme.Dim, Ux.L);
                        break;
                    }
                    case RowKind.Slider:
                    {
                        var sl = f.Sliders[r.Key];
                        var head = new Rectangle(label.X, at.Y + S(4), label.Width, S(22));
                        TextRenderer.DrawText(g, r.Label, fBody, head, Theme.Sub, Ux.L);
                        TextRenderer.DrawText(g, r.Value(), fBold, head, Theme.Text, Ux.R);
                        var t = hits[r.Key];
                        float v = (float)Math.Max(0, Math.Min(1, (sl.Get() - sl.Min) / (sl.Max - sl.Min)));
                        float hotWant = (hover == r.Key || drag == r.Key) ? 1f : 0f;
                        if (!sliderHotT.TryGetValue(r.Key, out float hotNow)) sliderHotT[r.Key] = hotNow = hotWant;
                        else if (Math.Abs(hotNow - hotWant) > 0.005f)
                            Motion.SpringTo(this, "slh:" + r.Key, hotNow, hotWant, val => { sliderHotT[r.Key] = val; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.86f);
                        Surface.DrawSlider(g, t, v, sliderHotT[r.Key], sl.Centred, s);
                        break;
                    }
                    case RowKind.Swatches:
                    case RowKind.Accents:
                    {
                        if (r.Kind == RowKind.Swatches) TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, at.Y + S(2), label.Width, S(22)), Theme.Sub, Ux.L);
                        var picked = r.Picked();
                        bool isPreset = false;
                        for (int i = 0; i < r.Colors.Length; i++)
                        {
                            string key = r.Key + ":" + i;
                            var box = hits[key];
                            var mid = new PointF(box.X + box.Width / 2f, box.Y + box.Height / 2f);
                            bool sel = r.Colors[i].ToArgb() == picked.ToArgb();
                            if (sel) { isPreset = true; Theme.Disc(g, mid, box.Width / 2f + S(2), Theme.Text); Theme.Disc(g, mid, box.Width / 2f, Theme.Card); }
                            Theme.Disc(g, mid, box.Width / 2f - (sel ? S(2.5f) : Motion.Lerp(S(3), S(0.5f), SwT(key))), r.Colors[i]);
                        }
                        if (r.Kind == RowKind.Accents && hits.TryGetValue(r.Key + ":custom", out var cbox))
                        {
                            string ckey = r.Key + ":custom";
                            var mid = new PointF(cbox.X + cbox.Width / 2f, cbox.Y + cbox.Height / 2f);
                            bool sel = !isPreset;
                            if (sel) { Theme.Disc(g, mid, cbox.Width / 2f + S(2), Theme.Text); Theme.Disc(g, mid, cbox.Width / 2f, Theme.Card); }
                            Color fill = sel ? picked : (hover == ckey ? Theme.CardHover : Theme.CardHi);
                            Theme.Disc(g, mid, cbox.Width / 2f - (sel ? S(2.5f) : Motion.Lerp(S(2), S(0.5f), SwT(ckey))), fill);
                            if (!sel) TextRenderer.DrawText(g, "+", fBold, cbox, hover == ckey ? Theme.Text : Theme.Sub, Ux.C);
                        }
                        break;
                    }
                    case RowKind.Buttons:
                        foreach (var b in r.Buttons)
                        {
                            var box = hits[b.Key];
                            bool off = b.Enabled != null && !b.Enabled();
                            if (b.Primary && !off)
                                Theme.FillAccent(g, box, S(7), hover == b.Key ? 1f : 0f, pressed == b.Key ? 1f : 0f, topHighlight: true);
                            else
                            {
                                Color bg = off ? Theme.CardSoft : pressed == b.Key ? Theme.CardPress : hover == b.Key ? Theme.CardHover : Theme.CardHi;
                                Box(g, box, bg, S(7));
                                if (!off) Theme.DrawTopHighlight(g, box, S(7));
                            }
                            TextRenderer.DrawText(g, b.Text, fBold, box, off ? Theme.Dim : b.Primary ? Theme.Ink : Theme.Text, Ux.C);
                        }
                        break;
                    case RowKind.Shortcut:
                    {
                        var keyHit = hits["key:" + r.Key];
                        bool waiting = listening == r.Key, clash = f.st.Shortcuts.Clashes(r.Key);
                        string keys = f.st.Shortcuts.Text(r.Key);
                        Rectangle clrHit = Rectangle.Empty;
                        bool hasClear = !waiting && keys.Length > 0 && hits.TryGetValue("keyclear:" + r.Key, out clrHit);
                        var box = hasClear ? Rectangle.Union(keyHit, clrHit) : keyHit;
                        TextRenderer.DrawText(g, r.Label, fBody, new Rectangle(label.X, box.Y, box.X - label.X - S(8), box.Height), Theme.Text, Ux.L);
                        bool hotBox = hover == "key:" + r.Key || hover == "keyclear:" + r.Key;
                        Box(g, box, hotBox ? Theme.CardHover : Theme.CardHi, S(7));
                        if (waiting) Theme.Stroke(g, new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1, box.Height - 1), Theme.Accent, S(7), Math.Max(1.5f, s * 1.5f));
                        string shownKeys = waiting ? (warning != null ? ShortcutMap.Show(pending) : "Press a key...") : f.st.Shortcuts.DisplayText(r.Key);
                        int rightPad = hasClear ? S(24) : S(8);
                        TextRenderer.DrawText(g, shownKeys, keys.Length > 0 || waiting ? fBold : fSmall, new Rectangle(box.X + S(8), box.Y, box.Width - S(8) - rightPad, box.Height),
                            waiting ? Theme.Accent : clash ? Theme.Red : keys.Length > 0 ? Theme.Text : Theme.Dim, Ux.C | TextFormatFlags.EndEllipsis);
                        if (hasClear)
                        {
                            bool clrHot = hover == "keyclear:" + r.Key;
                            TextRenderer.DrawText(g, "\u00D7", fSmall, hits["keyclear:" + r.Key], clrHot ? Theme.Text : Theme.Dim, Ux.C);
                        }
                        if (waiting && warning != null)
                            TextRenderer.DrawText(g, warning, fSmall, new Rectangle(label.X, box.Bottom + S(6), label.Width, at.Bottom - box.Bottom - S(4)), Theme.Red, NoteFlags);
                        break;
                    }
                    default:
                        if (r.Prominent)
                        {
                            using (var pen = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, Math.Max(1, s)))
                                g.DrawLine(pen, label.X, at.Y + S(2), label.Right, at.Y + S(2));
                            TextRenderer.DrawText(g, r.Value(), fBody, new Rectangle(label.X, at.Y + S(10), label.Width, at.Height - S(10)), Theme.Text, NoteFlags);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, r.Value(), fSmall, new Rectangle(label.X, at.Y + S(2), label.Width, at.Height), f.note != null && r.Key == "playernote" ? Theme.Text : Theme.Dim, NoteFlags);
                        }
                        break;
                }
            }

            void Box(Graphics g, Rectangle r, Color fill, float radius)
            {
                Theme.Fill(g, r, fill, radius);
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, radius, Math.Max(1, s));
            }

            void Pill(Graphics g, string key, RectangleF pill, bool on, bool off = false)
            {
                float target = on ? 1f : 0f;
                if (!toggleT.TryGetValue(key, out float t))
                {
                    t = target;
                    toggleT[key] = t;
                }
                else if (Math.Abs(t - target) > 0.001f)
                {
                    Motion.SpringTo(this, "tog:" + key, t, target, v => { toggleT[key] = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.85f);
                    t = toggleT[key];
                }
                Surface.DrawTogglePill(g, pill, t, hover == key ? 1f : 0f, pressed == key ? 1f : 0f, 0f, !off, s);
            }

            // ------------------------------------------------------------ picking a shortcut
            public void Listen(string action)
            {
                if (ShortcutMap.Action(action) == null) return;
                listening = action;
                warning = null;
                pending = Keys.None;
                Invalidate();
            }

            public void StopListening()
            {
                if (listening == null) return;
                listening = warning = null;
                pending = Keys.None;
                Invalidate();
            }

            public void Capture_(Keys key)
            {
                if (listening == null) return;
                if ((key & Keys.KeyCode) == Keys.Escape) { StopListening(); return; }
                if (key == Keys.Back || key == Keys.Delete) { f.st.Shortcuts.Clear(listening); StopListening(); f.Applied(); return; }
                if (ShortcutMap.IsModifierOnly(key)) return;
                if (!ShortcutMap.CanBind(key)) { pending = key; warning = ShortcutMap.Show(key) + " is kept for the window. Try another key, or Esc to cancel."; Invalidate(); return; }
                var other = f.st.Shortcuts.UsedBy(key, listening);
                if (other != null && pending != key)
                {
                    pending = key;
                    warning = ShortcutMap.Show(key) + " is already used by " + ShortcutMap.LabelFor(other, f.st.SeekShort, f.st.SeekLong, f.st.ZoomStep) + ". Press it again to move it here, or Esc to cancel.";
                    Invalidate();
                    return;
                }
                f.st.Shortcuts.Assign(listening, key);
                StopListening();
                f.Applied();
            }

            // ------------------------------------------------------------ mouse
            string HitAt(Point p)
            {
                DoLayout();
                if (!string.IsNullOrEmpty(searchQuery) && clearRect.Contains(p)) return "search:clear";
                if (p.X >= Content.X && p.Y < CardsArea.Y) return null;
                foreach (var kv in hits)
                {
                    if (kv.Key == "search:clear") continue;
                    if (kv.Key.StartsWith("keyclear:") && kv.Value.Contains(p) && p.X >= Content.X) return kv.Key;
                }
                foreach (var kv in hits)
                {
                    if (kv.Key == "search:clear" || kv.Key.StartsWith("keyclear:")) continue;
                    if (kv.Value.Contains(p) && (kv.Key.StartsWith("nav:") || p.X >= Content.X)) return Disabled(kv.Key) ? null : kv.Key;
                }
                return null;
            }

            // a greyed-out button: no hand cursor, no press
            bool Disabled(string key) => placed.Any(p => p.Row.Buttons != null && p.Row.Buttons.Any(b => b.Key == key && b.Enabled != null && !b.Enabled())
                || p.Row.Key == key && p.Row.Off != null && p.Row.Off());

            void Drag(int x)
            {
                if (!hits.TryGetValue(drag, out var t) || !f.Sliders.TryGetValue(drag, out var sl)) return;
                double v = Math.Max(0, Math.Min(1, (x - t.X - S(6)) / (double)Math.Max(1, t.Width - S(12))));
                f.SetValue(drag, sl.Min + v * (sl.Max - sl.Min), false);
            }

            public void MouseDownForTest(MouseButtons b) => OnMouseDown(new MouseEventArgs(b, 1, Content.X + 1, CardsArea.Y + 1, 0));

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left && searchRect.Contains(e.Location) && (string.IsNullOrEmpty(searchQuery) || !clearRect.Contains(e.Location)))
                {
                    FocusSearch();
                    return;
                }
                // picking a shortcut: a side mouse button is a key too
                if (listening != null && ShortcutMap.FromMouse(e.Button) != Keys.None) { Capture_(ShortcutMap.FromMouse(e.Button) | ModifierKeys); return; }
                if (sc.MouseDown(e)) return;
                string h = HitAt(e.Location);
                if (activeInputKey != null && h != activeInputKey) CommitInput();
                PopupMenu.CloseUnless(this, h);
                if (listening != null && h != "key:" + listening) StopListening();
                if (e.Button != MouseButtons.Left) return;
                pressed = h;
                if (h != null && f.Sliders.TryGetValue(h, out var slider))
                {
                    if (slider.Centred && e.Clicks >= 2) { pressed = null; Log.Safe(() => f.SetValue(h, 0)); return; }
                    drag = h; Capture = true; Drag(e.X);
                }
                Invalidate();
            }

            void CardHover(Point p)
            {
                int ci = p.X >= S(SideWidth) && p.Y >= CardsArea.Y ? cards.FindIndex(c => c.Contains(p)) : -1;
                if (ci == hotCard) return;
                if (hotCard >= 0) AnimateCard(hotCard, 0f);
                hotCard = ci;
                if (ci >= 0) AnimateCard(ci, 1f);
            }

            void AnimateCard(int i, float to)
            {
                float cur = cardT.TryGetValue(i, out var cv) ? cv : 0f;
                Motion.SpringTo(this, "card:" + i, cur, to, val => { cardT[i] = val; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.9f, epsilon: 0.01f);
            }

            float SwT(string key) => swT.TryGetValue(key, out var sv) ? sv : 0f;

            void SwatchAnim(string key, float to) =>
                Motion.SpringTo(this, "sw:" + key, SwT(key), to, val => { swT[key] = val; Invalidate(); }, naturalFreq: 38f, dampingRatio: 0.7f, epsilon: 0.01f);

            bool IsSwatchKey(string h) => placed.Any(p => (p.Row.Kind == RowKind.Swatches || p.Row.Kind == RowKind.Accents) && h.StartsWith(p.Row.Key + ":"));

            void UpdateHoverMotion(string h)
            {
                if (lastSwatchHot != h)
                {
                    if (lastSwatchHot != null) SwatchAnim(lastSwatchHot, 0f);
                    lastSwatchHot = h != null && IsSwatchKey(h) ? h : null;
                    if (lastSwatchHot != null) SwatchAnim(lastSwatchHot, 1f);
                }                bool onNav = h != null && h.StartsWith("nav:") && (h.Substring(4) != Page || !string.IsNullOrEmpty(searchQuery)) && hits.TryGetValue(h, out var nr);
                if (onNav && hits.TryGetValue(h, out nr))
                {
                    if (navHoverAlpha < 0.05f) navHoverY = nr.Y;
                    else Motion.SpringTo(this, "nhy", navHoverY, nr.Y, v => { navHoverY = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.84f, epsilon: 0.2f);
                    Motion.To(this, "nha", navHoverAlpha, 1f, Motion.HoverMs, v => { navHoverAlpha = v; Invalidate(); }, Motion.EaseOut);
                }
                else
                {
                    Motion.To(this, "nha", navHoverAlpha, 0f, Motion.HoverMs, v => { navHoverAlpha = v; Invalidate(); }, Motion.EaseOut);
                }

                var swRow = h != null ? placed.FirstOrDefault(p => p.Row.Kind == RowKind.Switch && p.Row.Key == h) : null;
                if (swRow != null && hits.TryGetValue(h, out var sr))
                {
                    float targetY = sr.Y + sc.Value;
                    float targetH = sr.Height;
                    if (rowHoverAlpha < 0.05f) { rowHoverY = targetY; rowHoverH = targetH; }
                    else
                    {
                        Motion.SpringTo(this, "rhy", rowHoverY, targetY, v => { rowHoverY = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.82f, epsilon: 0.2f);
                        Motion.SpringTo(this, "rhh", rowHoverH, targetH, v => { rowHoverH = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.9f, epsilon: 0.2f);
                    }
                    Motion.To(this, "rha", rowHoverAlpha, 1f, Motion.HoverMs, v => { rowHoverAlpha = v; Invalidate(); }, Motion.EaseOut);
                }
                else
                {
                    Motion.To(this, "rha", rowHoverAlpha, 0f, Motion.HoverMs, v => { rowHoverAlpha = v; Invalidate(); }, Motion.EaseOut);
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (drag != null) { Drag(e.X); return; }
                if (sc.MouseMove(e)) { if (hover != null) { hover = null; UpdateHoverMotion(null); Invalidate(); } Cursor = Cursors.Default; return; }
                string h = HitAt(e.Location);
                CardHover(e.Location);
                Cursor want = h != null ? Cursors.Hand : (searchRect.Contains(e.Location) ? Cursors.IBeam : Cursors.Default);
                if (Cursor != want) Cursor = want;
                if (h != hover) { hover = h; UpdateHoverMotion(h); Invalidate(); }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (drag != null) { var k = drag; drag = pressed = null; Capture = false; Log.Safe(() => f.SetValue(k, f.Sliders[k].Get())); return; }
                if (sc.MouseUp(e)) return;
                string was = pressed;
                pressed = null;
                Invalidate();
                if (e.Button == MouseButtons.Left && was != null && was == HitAt(e.Location)) Log.Safe(() => f.Press(was));
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                sc.CaptureLost();
                if (!Capture && drag != null) { var k = drag; drag = null; Log.Safe(() => f.SetValue(k, f.Sliders[k].Get())); }
            }

            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); CardHover(new Point(-9999, -9999)); if (hover != null) { hover = null; UpdateHoverMotion(null); Invalidate(); } }

            // the wheel scrolls the page (it never reaches the player's volume from here)
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                if (e is HandledMouseEventArgs handled) handled.Handled = true;
                DoLayout();
                var menu = PopupMenu.Current;
                if (menu != null && menu.Bounds.Contains(PointToScreen(e.Location))) { menu.Wheel(e.Delta); return; }
                PopupMenu.CloseCurrent();
                sc.Wheel(e.Delta, S(70));
            }

            protected override void OnResize(EventArgs e) { base.OnResize(e); sc?.Fit(); }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { Motion.Cancel(this); sc.Dispose(); fTitle.Dispose(); fHead.Dispose(); fBody.Dispose(); fSmall.Dispose(); fBold.Dispose(); fGlyph.Dispose(); fNav.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}
