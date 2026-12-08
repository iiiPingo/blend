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

    // The Sources tab of the stream window: the sources the user imported as .json files, a search box, the results as a poster
    // grid, and a show's episode list. Playing an episode hands off to the player (MainForm), which finds the video.
    sealed class SourcesPanel : MbControl
    {
        enum Screen { Search, Episodes }

        readonly Settings st;
        readonly Func<SourceClient> clientFor;
        readonly TextBox searchBox;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        Font fBody, fBold, fSmall, fHead;
        List<SourceDef> sources = new List<SourceDef>();
        string selectedId, status = "", hover;
        Screen screen = Screen.Search;
        List<SourceAnime> results = new List<SourceAnime>();
        SourceAnime openAnime;
        List<SourceEpisode> episodes = new List<SourceEpisode>();
        int scroll, contentH, cols = 3, cardW, cardH, posterH;
        bool busy, loadedOnce, sample;
        CancellationTokenSource cts = new CancellationTokenSource();
        readonly Dictionary<string, Image> posters = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> posterAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public event Action<SourcePlay> Play;
        public Action<string> Notice { get; set; }                   // a toast: a source file that was skipped, and why
        public Func<string> ImportPathOverride { get; set; }         // tests: stands in for the file dialog
        public Action<string> OpenFolderOverride { get; set; }
        public Func<string, Task<Image>> PosterFetch { get; set; }   // tests: no network

        public SourcesPanel(float scale, Settings settings, Func<SourceClient> client) : base(scale)
        {
            st = settings;
            clientFor = client;
            BackColor = Theme.Bg;
            BuildFonts();
            searchBox = TextInputs.Enhance(new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = fBody, Visible = false });
            searchBox.KeyDown += (o, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                _ = SearchAsync(searchBox.Text);
            };
            // like the other tabs: the box shows only while it has text or focus, so the placeholder under it can be drawn
            searchBox.GotFocus += (o, e) => { searchBox.Visible = true; Invalidate(); };
            searchBox.LostFocus += (o, e) => { if (searchBox.Text.Length == 0) searchBox.Visible = false; Invalidate(); };
            searchBox.TextChanged += (o, e) => { if (searchBox.Text.Length > 0) searchBox.Visible = true; };
            Controls.Add(searchBox);
        }

        void BuildFonts()
        {
            var a = fBody; var b = fBold; var c = fSmall; var d = fHead;
            fBody = Theme.Ui(9.5f, s); fBold = Theme.UiSemi(9.25f, s); fSmall = Theme.Ui(8.5f, s); fHead = Theme.UiSemi(11f, s);
            a?.Dispose(); b?.Dispose(); c?.Dispose(); d?.Dispose();
            if (searchBox != null) searchBox.Font = fBody;
        }
        protected override void OnScaleChanged() { BuildFonts(); Relayout(); }

        // ---------------------------------------------------------------- state
        public IReadOnlyList<SourceDef> Sources => sources;
        public string SelectedId => selectedId;
        public IReadOnlyList<SourceAnime> Results => results;
        public IReadOnlyList<SourceEpisode> Episodes => episodes;
        public string Status => status;
        public bool OnEpisodes => screen == Screen.Episodes;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { Relayout(); return hits; } }

        SourceDef Selected => sources.FirstOrDefault(x => x.Id == selectedId);
        IEnumerable<SourceDef> Shown => sources.Where(x => st.SourceLang == "all" || x.Lang == st.SourceLang);
        List<string> Langs => sources.Select(x => x.Lang).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

        // the tab was opened: read the folder once
        public void Activate()
        {
            if (!loadedOnce) Reload();
            Relayout();
            FocusSearch();
        }

        public void Reload()
        {
            loadedOnce = true;
            var load = SourceStore.Load(Paths.Sources);
            foreach (var err in load.Errors) Notice?.Invoke("Skipped " + err);
            SetSources(load.Sources);
        }

        public void SetSources(IEnumerable<SourceDef> list)
        {
            loadedOnce = true;
            sources = list.ToList();
            if (st.SourceLang != "all" && !sources.Any(x => x.Lang == st.SourceLang)) st.SourceLang = "all";
            if (Selected == null || !Shown.Contains(Selected)) selectedId = Shown.FirstOrDefault()?.Id;
            screen = Screen.Search;
            Relayout();
            Invalidate();
        }

        public void FocusSearch() { if (sources.Count > 0 && screen == Screen.Search && Selected != null) { searchBox.Visible = true; searchBox.Focus(); searchBox.SelectAll(); } }

        public bool HandleEscape()
        {
            if (screen != Screen.Episodes) return false;
            Back();
            return true;
        }

        void Back() { screen = Screen.Search; episodes = new List<SourceEpisode>(); openAnime = null; scroll = 0; status = results.Count == 0 ? "" : status; Relayout(); Invalidate(); }

        // ---------------------------------------------------------------- doing things
        void SelectSource(string id)
        {
            if (selectedId == id) return;
            selectedId = id;
            results = new List<SourceAnime>();
            status = "";
            scroll = 0;
            if (!string.IsNullOrWhiteSpace(searchBox.Text)) _ = SearchAsync(searchBox.Text);
            Relayout(); Invalidate();
        }

        void SetLang(string lang)
        {
            st.SourceLang = lang;
            st.Save();
            if (Selected == null || !Shown.Contains(Selected)) { selectedId = Shown.FirstOrDefault()?.Id; results = new List<SourceAnime>(); status = ""; }
            Relayout(); Invalidate();
        }

        public async Task SearchAsync(string query)
        {
            var def = Selected;
            if (def == null || busy || string.IsNullOrWhiteSpace(query)) return;
            busy = true;
            status = "Searching " + def.Name + "...";
            Invalidate();
            try
            {
                var found = await clientFor().SearchAsync(def, query, cts.Token);
                if (IsDisposed || selectedId != def.Id) return;
                results = found;
                scroll = 0;
                status = found.Count == 0 ? "No results" : "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) { results = new List<SourceAnime>(); status = ex is SourceException ? ex.Message : "Couldn't search " + def.Name + "."; } }
            finally { busy = false; if (!IsDisposed) { Relayout(); Invalidate(); } }
        }

        public async Task OpenAnimeAsync(SourceAnime anime)
        {
            var def = Selected;
            if (def == null || busy || anime == null) return;
            busy = true;
            status = "Getting the episodes...";
            Invalidate();
            try
            {
                var eps = await clientFor().EpisodesAsync(def, anime, cts.Token);
                if (IsDisposed || selectedId != def.Id) return;
                openAnime = anime;
                episodes = eps;
                screen = Screen.Episodes;
                scroll = 0;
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

        void Import()
        {
            string path = ImportPathOverride != null ? ImportPathOverride() : PickJson();
            if (string.IsNullOrEmpty(path)) return;
            string error = SourceStore.Import(Paths.Sources, path);
            if (error != null) { status = error; Invalidate(); return; }
            Reload();
            status = sources.Count > 0 ? "" : status;
        }

        string PickJson()
        {
            using (var d = new OpenFileDialog { Title = "Import a source", Filter = "Source files (*.json)|*.json", CheckFileExists = true })
                return d.ShowDialog(FindForm()) == DialogResult.OK ? d.FileName : null;
        }

        void OpenFolder()
        {
            Directory.CreateDirectory(Paths.Sources);
            if (OpenFolderOverride != null) { OpenFolderOverride(Paths.Sources); return; }
            Log.Safe(() => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Paths.Sources + "\"") { UseShellExecute = true }));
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

        // ---------------------------------------------------------------- layout
        void Relayout()
        {
            hits.Clear();
            int pad = S(16), W = Width, y = pad;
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
                hits["back"] = new Rectangle(pad, y, S(86), S(32));
                y += S(32) + S(12);
                contentH = episodes.Count * S(44) + S(8);
                hits["list"] = new Rectangle(pad, y, W - pad * 2, Math.Max(S(60), Height - y - pad));
                for (int i = 0; i < episodes.Count; i++)
                {
                    var r = new Rectangle(pad, y + i * S(44) - scroll, W - pad * 2, S(40));
                    if (r.Bottom > y && r.Top < Height) hits["ep:" + i.ToString(CultureInfo.InvariantCulture)] = r;
                }
                return;
            }

            // language filter (only when the sources speak more than one)
            var langs = Langs;
            if (langs.Count > 1)
            {
                int x = pad;
                foreach (var l in new[] { "all" }.Concat(langs))
                {
                    int w = Measure(l == "all" ? "All" : l.ToUpperInvariant(), fBold) + S(22);
                    hits["lang:" + l] = new Rectangle(x, y, w, S(26));
                    x += w + S(6);
                }
                y += S(26) + S(10);
            }
            // source pills, wrapping onto more rows
            int px = pad;
            foreach (var d in Shown)
            {
                int w = Measure(d.Name, fBold) + S(28) + (d.Lang != null ? S(34) : 0);
                if (px + w > W - pad && px > pad) { px = pad; y += S(34); }
                hits["src:" + d.Id] = new Rectangle(px, y, w, S(30));
                px += w + S(8);
            }
            y += S(30) + S(12);

            var box = new Rectangle(pad, y, W - pad * 2, S(36));
            hits["search"] = box;
            int h = searchBox.PreferredHeight;
            searchBox.SetBounds(box.X + S(14), box.Y + (box.Height - h) / 2, Math.Max(S(40), box.Width - S(28)), h);
            searchBox.Visible = Selected != null && (searchBox.Focused || searchBox.Text.Length > 0);
            y = box.Bottom + S(14);

            int avail = W - pad * 2, gap = S(12);
            cols = Math.Max(2, (avail + gap) / (S(132) + gap));
            cardW = (avail - (cols - 1) * gap) / cols;
            posterH = (int)Math.Round((cardW - S(12)) * 1.45f);
            cardH = S(6) + posterH + S(8) + S(34);
            hits["grid"] = new Rectangle(pad, y, avail, Math.Max(S(60), Height - y - pad));
            int rows = (results.Count + cols - 1) / cols;
            contentH = rows > 0 ? rows * (cardH + gap) : 0;
            scroll = Math.Max(0, Math.Min(Math.Max(0, contentH - hits["grid"].Height), scroll));
            for (int i = 0; i < results.Count; i++)
            {
                var r = new Rectangle(pad + (i % cols) * (cardW + gap), y + (i / cols) * (cardH + gap) - scroll, cardW, cardH);
                if (r.Bottom > y && r.Top < Height) hits["card:" + i.ToString(CultureInfo.InvariantCulture)] = r;
            }
        }

        int Measure(string text, Font f) => TextRenderer.MeasureText(text ?? "", f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            foreach (var kv in hits)
            {
                if (kv.Key == "list" || kv.Key == "grid" || kv.Key == "search" || kv.Key == "empty:card") continue;
                if (!kv.Value.Contains(p)) continue;
                if ((kv.Key.StartsWith("ep:") || kv.Key.StartsWith("card:")) && !(hits.TryGetValue(screen == Screen.Episodes ? "list" : "grid", out var area) && area.Contains(p))) continue;
                return kv.Key;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); string h = HitAt(e.Location); if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = null; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!hits.TryGetValue(screen == Screen.Episodes ? "list" : "grid", out var area)) return;
            scroll = Math.Max(0, Math.Min(Math.Max(0, contentH - area.Height), scroll - e.Delta));
            Relayout(); Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Click_(HitAt(e.Location), e.Location); }

        void Click_(string key, Point p)
        {
            if (hits.TryGetValue("search", out var sb) && sb.Contains(p) && Selected != null) { searchBox.Visible = true; searchBox.Focus(); return; }
            if (key == null) return;
            if (key == "import") Import();
            else if (key == "folder") OpenFolder();
            else if (key == "back") Back();
            else if (key.StartsWith("lang:")) SetLang(key.Substring(5));
            else if (key.StartsWith("src:")) SelectSource(key.Substring(4));
            else if (key.StartsWith("card:") && int.TryParse(key.Substring(5), out int ci) && ci >= 0 && ci < results.Count) _ = OpenAnimeAsync(results[ci]);
            else if (key.StartsWith("ep:") && int.TryParse(key.Substring(3), out int ei)) PlayEpisode(ei);
        }

        public void ClickForTest(Point p) { Relayout(); Click_(HitAt(p), p); }
        public void SetResultsForTest(IEnumerable<SourceAnime> found) { sample = true; results = found.ToList(); status = results.Count == 0 ? "No results" : ""; scroll = 0; Relayout(); Invalidate(); }
        public void SetEpisodesForTest(SourceAnime anime, IEnumerable<SourceEpisode> eps) { sample = true; openAnime = anime; episodes = eps.ToList(); screen = Screen.Episodes; scroll = 0; Relayout(); Invalidate(); }
        public void SetSearchTextForTest(string t) => searchBox.Text = t;

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Relayout();
            if (sources.Count == 0) { DrawEmpty(g); return; }
            if (screen == Screen.Episodes) { DrawEpisodes(g); return; }

            foreach (var kv in hits)
            {
                string k = kv.Key;
                if (k.StartsWith("lang:"))
                {
                    bool on = st.SourceLang == k.Substring(5);
                    Pill(g, kv.Value, k.Substring(5) == "all" ? "All" : k.Substring(5).ToUpperInvariant(), on, hover == k, null);
                }
                else if (k.StartsWith("src:"))
                {
                    var d = sources.First(x => x.Id == k.Substring(4));
                    Pill(g, kv.Value, d.Name, selectedId == d.Id, hover == k, d.LangLabel);
                }
            }
            if (hits.TryGetValue("search", out var box))
            {
                Surface.DrawRecessedField(g, box, S(9), s);
                Theme.Stroke(g, new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1, box.Height - 1), Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(9), Math.Max(1, s));
                if (searchBox.Text.Length == 0 && !searchBox.Focused)
                    TextRenderer.DrawText(g, Selected != null ? "Search " + Selected.Name : "Pick a source", fSmall, new Rectangle(box.X + S(14), box.Y, box.Width - S(28), box.Height), Theme.Dim, Ux.L);
            }
            if (!hits.TryGetValue("grid", out var area)) return;
            if (results.Count == 0)
            {
                string msg = status.Length > 0 ? status : "Search a source to see shows";
                TextRenderer.DrawText(g, msg, fBody, new Rectangle(area.X, area.Y + S(24), area.Width, S(24)), Theme.Dim, Ux.C);
                return;
            }
            var state = g.Save();
            g.SetClip(area);
            foreach (var kv in hits)
            {
                if (!kv.Key.StartsWith("card:")) continue;
                int i = int.Parse(kv.Key.Substring(5), CultureInfo.InvariantCulture);
                DrawCard(g, kv.Value, results[i], hover == kv.Key);
            }
            g.Restore(state);
            if (status.Length > 0) TextRenderer.DrawText(g, status, fSmall, new Rectangle(area.X, area.Bottom - S(22), area.Width, S(20)), Theme.Sub, Ux.C);
        }

        void Pill(Graphics g, Rectangle r, string text, bool on, bool hot, string badge)
        {
            if (on) Theme.FillAccent(g, r, S(8), topHighlight: true);
            else Theme.Fill(g, r, hot ? Theme.CardHover : Theme.Card, S(8));
            int tx = r.X;
            if (badge != null)
            {
                var br = new Rectangle(r.X + S(8), r.Y + (r.Height - S(18)) / 2, S(26), S(18));
                Theme.Fill(g, br, on ? Color.FromArgb(60, Theme.Ink) : Theme.AccentSoft, S(5));
                TextRenderer.DrawText(g, badge, fSmall, br, on ? Theme.Ink : Theme.Accent, Ux.C);
                tx = br.Right;
            }
            TextRenderer.DrawText(g, text, fBold, new Rectangle(tx, r.Y, r.Right - tx, r.Height), on ? Theme.Ink : Theme.Text, badge != null ? Ux.C : Ux.C);
        }

        void DrawCard(Graphics g, Rectangle r, SourceAnime a, bool hot)
        {
            Surface.DrawElevatedCard(g, r, S(9), s, hot ? 1f : 0f);
            var img = new Rectangle(r.X + S(6), r.Y + S(6), r.Width - S(12), posterH);
            Image poster;
            if (a.Poster != null && posters.TryGetValue(a.Poster, out poster))
            {
                var state = g.Save();
                using (var path = Theme.Round(img, S(6))) g.SetClip(path, CombineMode.Intersect);
                g.DrawImage(poster, img);
                g.Restore(state);
            }
            else
            {
                Theme.Fill(g, img, Theme.CardSoft, S(6));
                AskPoster(a);
            }
            MixedText.Draw(g, a.Name(st.AnimeTitle), fBold, new Rectangle(r.X + S(8), img.Bottom + S(6), r.Width - S(16), S(22)), Theme.Text);
            if (a.MalId > 0) TextRenderer.DrawText(g, "MAL " + a.MalId.ToString(CultureInfo.InvariantCulture), fSmall, new Rectangle(r.X + S(8), img.Bottom + S(26), r.Width - S(16), S(14)), Theme.Dim, Ux.L);
        }

        void DrawEpisodes(Graphics g)
        {
            if (hits.TryGetValue("back", out var back)) Pill(g, back, "‹  Back", false, hover == "back", null);
            int pad = S(16);
            if (openAnime != null && hits.TryGetValue("back", out var b2))
                MixedText.Draw(g, openAnime.Name(st.AnimeTitle), fHead, new Rectangle(b2.Right + S(14), b2.Y, Width - b2.Right - S(14) - pad, b2.Height), Theme.Text);
            if (!hits.TryGetValue("list", out var area)) return;
            if (episodes.Count == 0) { TextRenderer.DrawText(g, status, fBody, new Rectangle(area.X, area.Y + S(24), area.Width, S(24)), Theme.Dim, Ux.C); return; }
            var state = g.Save();
            g.SetClip(area);
            foreach (var kv in hits)
            {
                if (!kv.Key.StartsWith("ep:")) continue;
                int i = int.Parse(kv.Key.Substring(3), CultureInfo.InvariantCulture);
                var r = kv.Value;
                Theme.Fill(g, r, hover == kv.Key ? Theme.CardHover : Theme.Card, S(8));
                TextRenderer.DrawText(g, episodes[i].Label, fBody, new Rectangle(r.X + S(14), r.Y, r.Width - S(60), r.Height), Theme.Text, Ux.L);
                TextRenderer.DrawText(g, Theme.GPlay, fBody, new Rectangle(r.Right - S(40), r.Y, S(30), r.Height), Theme.Accent, Ux.C);
            }
            g.Restore(state);
        }

        void DrawEmpty(Graphics g)
        {
            if (!hits.TryGetValue("empty:card", out var card)) return;
            Surface.DrawElevatedCard(g, card, S(12), s);
            TextRenderer.DrawText(g, "No sources yet", fHead, new Rectangle(card.X, card.Y + S(18), card.Width, S(26)), Theme.Text, Ux.C);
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
                foreach (var img in posters.Values) img.Dispose();
                posters.Clear();
                fBody?.Dispose(); fBold?.Dispose(); fSmall?.Dispose(); fHead?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
