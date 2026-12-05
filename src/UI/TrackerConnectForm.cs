using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Modern dark/OLED dialog for connecting MAL or AniList: minimal main window + sleek Guide sheet.
    sealed class TrackerConnectForm : Form
    {
        const int FormW = 472, FormH = 342;

        float s;
        readonly Tracker tracker;
        readonly Settings st;
        readonly bool isAniList;
        readonly string verifier;
        readonly Action<string> copyOverride;

        readonly TextBox idBox, pasteBox;
        readonly FlatBtn guideBtn, cancelBtn, connectBtn;
        readonly CardBtn openBtn;
        Font fTitle, fSub, fLabel, fInput, fSmall;
        Rectangle cardRect, idRect, pasteRect;
        bool busy;

        sealed class CardBtn : MbControl
        {
            bool hover, down;
            Font ownedFont;
            public CardBtn(string text, float scale) : base(scale)
            {
                Text = text;
                BackColor = Theme.Card;
                BuildFont();
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.Selectable, true);
            }
            void BuildFont() { var o = ownedFont; ownedFont = Theme.UiSemi(9.25f, s); Font = ownedFont; o?.Dispose(); }
            protected override void OnScaleChanged() => BuildFont();
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = true; Invalidate(); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
            protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) OnClick(EventArgs.Empty); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Card);
                var r = new Rectangle(0, 0, Width - 1, Height - 1);
                Color bg = !Enabled ? Theme.CardSoft : (down || hover ? Theme.CardHover : Theme.CardHi);
                Theme.Fill(g, r, bg, S(7));
                Color border = Focused && Enabled ? Theme.Accent : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f)), border, S(7), Math.Max(1, s));
                TextRenderer.DrawText(g, Text, Font, r, Enabled ? Theme.Text : Theme.Dim, Ux.C);
            }
            protected override void Dispose(bool disposing) { if (disposing) ownedFont?.Dispose(); base.Dispose(disposing); }
        }

        public TrackerGuideForm LastGuideForTest { get; private set; }

        public TrackerConnectForm(float scale, Tracker tracker, Settings settings, Action<string> copyOverride = null)
        {
            s = scale;
            this.tracker = tracker;
            st = settings;
            this.copyOverride = copyOverride;
            isAniList = tracker is AniListTracker;
            verifier = MalTracker.NewVerifier();

            Text = "Connect " + tracker.Name;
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

            guideBtn = new FlatBtn("Guide", s) { BackColor = Theme.Bg };
            guideBtn.Click += (o, e) => OpenGuide();

            idBox = MakeInput(isAniList ? st.AniListClientId : st.MalClientId);
            pasteBox = MakeInput("");

            openBtn = new CardBtn("Open sign-in page", s);
            openBtn.Click += (o, e) => OpenSignIn();

            cancelBtn = new FlatBtn("Cancel", s) { BackColor = Theme.Bg };
            cancelBtn.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };

            connectBtn = new FlatBtn("Connect", s, true) { BackColor = Theme.Bg };
            connectBtn.Click += (o, e) => ConnectAsync();

            Controls.AddRange(new Control[] { guideBtn, idBox, openBtn, pasteBox, cancelBtn, connectBtn });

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
            if (idBox != null) idBox.Font = fInput;
            if (pasteBox != null) pasteBox.Font = fInput;
        }

        void LayoutControls()
        {
            int pad = S(20), w = ClientSize.Width - pad * 2;
            guideBtn.Size = new Size(S(82), S(30));
            guideBtn.Location = new Point(ClientSize.Width - pad - guideBtn.Width, S(18));

            cardRect = new Rectangle(pad, S(68), w, S(204));
            int cx = cardRect.X + S(16), cw = cardRect.Width - S(32);

            idRect = new Rectangle(cx, cardRect.Y + S(36), cw, S(34));
            PlaceInput(idBox, idRect);

            openBtn.Size = new Size(S(168), S(32));
            openBtn.Location = new Point(cx, idRect.Bottom + S(12));

            pasteRect = new Rectangle(cx, openBtn.Bottom + S(34), cw, S(34));
            PlaceInput(pasteBox, pasteRect);

            int fy = cardRect.Bottom + S(18);
            connectBtn.Size = new Size(S(96), S(34));
            connectBtn.Location = new Point(ClientSize.Width - pad - connectBtn.Width, fy);
            cancelBtn.Size = new Size(S(88), S(34));
            cancelBtn.Location = new Point(connectBtn.Left - S(10) - cancelBtn.Width, fy);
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
            foreach (var b in new MbControl[] { guideBtn, openBtn, cancelBtn, connectBtn }) b.SetScale(s);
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
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            if (keyData == Keys.Enter && !busy && (idBox.Focused || pasteBox.Focused)) { ConnectAsync(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (idRect.Contains(e.Location)) { idBox.Visible = true; idBox.Focus(); Invalidate(); }
            else if (pasteRect.Contains(e.Location)) { pasteBox.Visible = true; pasteBox.Focus(); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            int pad = S(20);
            int titleW = Math.Max(S(100), guideBtn.Left - pad - S(12));
            TextRenderer.DrawText(g, "Connect " + tracker.Name, fTitle, new Rectangle(pad, S(14), titleW, S(24)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, isAniList ? "Sync watched episodes to AniList" : "Sync watched episodes to MyAnimeList",
                fSub, new Rectangle(pad, S(39), titleW, S(18)), Theme.Dim, Ux.L);

            Surface.DrawElevatedCard(g, cardRect, S(10), s);
            Theme.Stroke(g, new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1, cardRect.Height - 1),
                Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));

            int cx = cardRect.X + S(16), cw = cardRect.Width - S(32);
            TextRenderer.DrawText(g, "Client ID", fLabel, new Rectangle(cx, cardRect.Y + S(14), cw, S(20)), Theme.Sub, Ux.L);
            DrawInputShell(g, idRect, idBox.Focused, TextInputs.FocusAmount(idBox), idBox.Text.Length == 0 ? "Paste your Client ID" : null);

            string pasteTitle = isAniList ? "Access token" : "Redirect URL";
            string pastePlaceholder = isAniList ? "Paste the token shown on AniList" : "Paste http://localhost/?code=... from your browser";
            TextRenderer.DrawText(g, pasteTitle, fLabel, new Rectangle(cx, openBtn.Bottom + S(12), cw, S(20)), Theme.Sub, Ux.L);
            DrawInputShell(g, pasteRect, pasteBox.Focused, TextInputs.FocusAmount(pasteBox), pasteBox.Text.Length == 0 ? pastePlaceholder : null);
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

        public TrackerGuideForm CreateGuide() => new TrackerGuideForm(s, isAniList, copyOverride) { TopMost = TopMost };

        void OpenGuide()
        {
            using (var g = CreateGuide())
            {
                LastGuideForTest = g;
                g.ShowDialog(this);
            }
        }

        void FocusInput(TextBox tb)
        {
            tb.Visible = true;
            tb.Focus();
            Invalidate();
        }

        void OpenSignIn()
        {
            string cid = idBox.Text.Trim();
            if (cid.Length == 0) { FocusInput(idBox); return; }
            string url = isAniList ? AniListTracker.SignInUrl(cid) : MalTracker.SignInUrl(cid, verifier);
            Log.Safe(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
        }

        async void ConnectAsync()
        {
            if (busy || IsDisposed || Disposing) return;
            string cid = idBox.Text.Trim(), got = pasteBox.Text.Trim();
            if (cid.Length == 0) { FocusInput(idBox); return; }
            if (got.Length == 0) { FocusInput(pasteBox); return; }
            try
            {
                busy = true;
                Cursor = Cursors.WaitCursor;
                connectBtn.Enabled = false;
                openBtn.Enabled = false;
                if (isAniList)
                {
                    int at = got.IndexOf("access_token=", StringComparison.Ordinal);
                    if (at >= 0) { got = got.Substring(at + 13); int amp = got.IndexOf('&'); if (amp >= 0) got = got.Substring(0, amp); }
                    await ((AniListTracker)tracker).SignInAsync(got);
                    if (IsDisposed || Disposing) return;
                    st.AniListClientId = cid;
                }
                else
                {
                    var mal = (MalTracker)tracker;
                    mal.ClientId = cid;
                    string code = MalTracker.CodeFrom(got);
                    if (code == null)
                    {
                        BlendDialog.Show(this, "That doesn't look like the redirect address with ?code= in it.", "Connect MAL", MessageBoxButtons.OK, s);
                        return;
                    }
                    await mal.SignInAsync(code, verifier);
                    if (IsDisposed || Disposing) return;
                    st.MalClientId = cid;
                }
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    BlendDialog.Show(this, "Couldn't connect: " + ex.Message, "Connect " + tracker.Name, MessageBoxButtons.OK, s);
            }
            finally
            {
                busy = false;
                if (!IsDisposed && !Disposing) { Cursor = Cursors.Default; connectBtn.Enabled = true; openBtn.Enabled = true; }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle?.Dispose(); fSub?.Dispose(); fLabel?.Dispose(); fInput?.Dispose(); fSmall?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Sleek custom-drawn modal guide sheet for MAL and AniList setup: numbered steps, one-click Copy buttons,
    // clickable API page link, and Common fixes. Uses SmoothScroller with zero native scrollbars or white controls.
    sealed class TrackerGuideForm : Form
    {
        const int FormW = 540, FormH = 560;

        float s;
        readonly bool isAniList;
        readonly Action<string> copyOverride;
        readonly GuideView view;

        public TrackerGuideForm(float scale, bool isAniList, Action<string> copyOverride = null)
        {
            s = scale;
            this.isAniList = isAniList;
            this.copyOverride = copyOverride;

            Text = isAniList ? "AniList setup guide" : "MAL setup guide";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(FormW), S(FormH));
            KeyPreview = true;

            view = new GuideView(this) { Dock = DockStyle.Fill };
            Controls.Add(view);
        }

        int S(float v) => (int)Math.Round(v * s);

        public IReadOnlyDictionary<string, Rectangle> Hits => view.Hits;
        public string GuideText => view.AllText;
        public void Press(string key) => view.Press(key);
        public void ScrollTo(int y) => view.ScrollTo(y);

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            view.SetScale(s);
            ClientSize = new Size(S(FormW), S(FormH));
            view.Relayout();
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
                view.Relayout();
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

        sealed class GuideView : Control
        {
            readonly TrackerGuideForm f;
            float s;
            readonly SmoothScroller sc;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
            Font fTitle, fHead, fBody, fSmall, fBold, fMono;
            string hover, copiedKey;
            long copiedUntilMs;
            int contentHeight;

            readonly string devUrl;
            readonly List<Tuple<string, string, string>> copyItems; // key, label, value
            readonly string[] steps;
            readonly string[] fixes;

            public GuideView(TrackerGuideForm form)
            {
                f = form;
                s = form.s;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BuildFonts();

                devUrl = f.isAniList ? "https://anilist.co/settings/developer" : "https://myanimelist.net/apiconfig";
                copyItems = new List<Tuple<string, string, string>>
                {
                    Tuple.Create("copy:redirect", f.isAniList ? "Redirect URL" : "App Redirect URL", f.isAniList ? AniListTracker.RedirectUrl : MalTracker.RedirectUrl),
                };
                if (!f.isAniList)
                    copyItems.Add(Tuple.Create("copy:desc", "App Description", MalTracker.Description));

                steps = f.isAniList
                    ? new[]
                    {
                        "Open the AniList Developer page below while signed in and click Create New Application.",
                        "Enter any name (for example Blend). Applications can't be deleted on AniList, so pick a sensible name.",
                        "Paste the Redirect URL below (" + AniListTracker.RedirectUrl + ") and click Save.",
                        "Copy only the short numeric Client ID (keep the Client Secret private) into Blend, then click Open sign-in page.",
                        "Approve the request, copy the full token shown on AniList into Blend, and click Connect. Tokens last one year.",
                    }
                    : new[]
                    {
                        "Open the MAL API page below and click Create ID. Blend only needs the Client ID (no Client Secret).",
                        "Set App Type to " + MalTracker.AppType + " (not web), paste the App Redirect URL (" + MalTracker.RedirectUrl + ") and App Description below.",
                        "Set Commercial / Non-Commercial to non-commercial, Purpose of Use to hobbyist, enter your name, and tick the agreement box yourself.",
                        "Click Submit, then Edit on your new app, and copy the Client ID into Blend.",
                        "Click Open sign-in page, then Allow. Copy the full address bar URL (http://localhost/?code=...) into Blend and click Connect.",
                    };

                fixes = f.isAniList
                    ? new[]
                    {
                        "Error instead of a token: Redirect URL must match " + AniListTracker.RedirectUrl + " exactly.",
                        "Invalid client: paste the short numeric Client ID, not the Client Secret.",
                        "Token rejected: copy the entire token with no extra spaces.",
                    }
                    : new[]
                    {
                        "MAL asks for a secret: pick App Type \"" + MalTracker.AppType + "\", not \"web\".",
                        "Redirect error: App Redirect URL must match " + MalTracker.RedirectUrl + " exactly.",
                        "Browser says it can't connect after Allow: that is expected. Copy the full address from the browser address bar (it has ?code=...).",
                    };

                sc = new SmoothScroller(this, () => contentHeight - ScrollArea.Height) { S = v => S(v), TopInset = () => ScrollArea.Y + S(2) };
            }

            public string AllText => string.Join("\n", new[] { devUrl, "Common fixes" }.Concat(copyItems.Select(x => x.Item2 + " " + x.Item3)).Concat(steps).Concat(fixes));
            public IReadOnlyDictionary<string, Rectangle> Hits { get { Measure(); return hits; } }

            int S(float v) => (int)Math.Round(v * s);
            Rectangle ScrollArea => new Rectangle(0, S(56), Width, Math.Max(S(80), Height - S(56)));

            void BuildFonts()
            {
                var o1 = fTitle; var o2 = fHead; var o3 = fBody; var o4 = fSmall; var o5 = fBold; var o6 = fMono;
                fTitle = Theme.UiSemi(12.5f, s);
                fHead = Theme.UiSemi(10f, s);
                fBody = Theme.Ui(9.25f, s);
                fSmall = Theme.Ui(8.5f, s);
                fBold = Theme.UiSemi(9f, s);
                fMono = Theme.Ui(8.75f, s);
                o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose(); o6?.Dispose();
            }

            public void SetScale(float ns) { s = ns; BuildFonts(); }
            public void Relayout() { Measure(); sc.Fit(); Invalidate(); }
            public void ScrollTo(int y) { Measure(); sc.JumpTo(y); Invalidate(); }

            const TextFormatFlags WrapFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

            int WrapH(string text, Font font, int width) =>
                TextRenderer.MeasureText(text ?? "", font, new Size(Math.Max(S(80), width), int.MaxValue), WrapFlags).Height;

            void Measure()
            {
                // Paint computes exact hit rects; here we compute layout when needed without graphics
                hits.Clear();
                hits["close"] = new Rectangle(Width - S(20) - S(72), S(14), S(72), S(28));
                int pad = S(18), w = Math.Max(S(200), Width - pad * 2), y = ScrollArea.Y + S(4) - sc.Value;

                // API link card
                int linkH = S(58);
                hits["open:dev"] = new Rectangle(pad + w - S(14) - S(94), y + S(14), S(94), S(30));
                y += linkH + S(10);

                // Copy values card
                int copyTop = y;
                y += S(34);
                foreach (var item in copyItems)
                {
                    int valW = w - S(32) - S(78);
                    int vh = Math.Max(S(20), WrapH(item.Item3, fMono, valW - S(16)));
                    int rowH = S(22) + vh + S(16);
                    hits[item.Item1] = new Rectangle(pad + w - S(16) - S(68), y + S(20), S(68), S(28));
                    y += rowH + S(6);
                }
                y += S(6) + S(10);

                // Steps card
                y += S(34);
                for (int i = 0; i < steps.Length; i++)
                    y += Math.Max(S(24), WrapH(steps[i], fBody, w - S(64))) + S(10);
                y += S(8) + S(10);

                // Common fixes card
                y += S(34);
                for (int i = 0; i < fixes.Length; i++)
                    y += Math.Max(S(20), WrapH(fixes[i], fSmall, w - S(48))) + S(8);
                y += S(10);

                contentHeight = (y + sc.Value) - ScrollArea.Y + S(14);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Measure();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);

                var sa = ScrollArea;
                g.SetClip(sa);

                int pad = S(18), w = Math.Max(S(200), Width - pad * 2), y = sa.Y + S(4) - sc.Value;
                Color border = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;

                // 1. API page link card
                var linkCard = new Rectangle(pad, y, w, S(58));
                DrawCard(g, linkCard, border);
                var openBtn = hits["open:dev"];
                TextRenderer.DrawText(g, f.isAniList ? "AniList Developer Settings" : "MyAnimeList API Config",
                    fHead, new Rectangle(linkCard.X + S(16), linkCard.Y + S(10), openBtn.Left - linkCard.X - S(24), S(20)), Theme.Text, Ux.L);
                TextRenderer.DrawText(g, devUrl, fSmall,
                    new Rectangle(linkCard.X + S(16), linkCard.Y + S(31), openBtn.Left - linkCard.X - S(24), S(18)), Theme.Accent, Ux.L);
                DrawPillButton(g, openBtn, "Open page", true, hover == "open:dev");
                y = linkCard.Bottom + S(10);

                // 2. Copy values card
                int copyTop = y;
                int cy = y + S(34);
                var copyBoxes = new List<Tuple<Tuple<string, string, string>, Rectangle, int>>();
                foreach (var item in copyItems)
                {
                    int valW = w - S(32) - S(78);
                    int vh = Math.Max(S(20), WrapH(item.Item3, fMono, valW - S(16)));
                    int rowH = S(22) + vh + S(16);
                    copyBoxes.Add(Tuple.Create(item, new Rectangle(pad + S(16), cy, w - S(32), rowH), vh));
                    cy += rowH + S(6);
                }
                var copyCard = new Rectangle(pad, copyTop, w, cy - copyTop + S(6));
                DrawCard(g, copyCard, border);
                TextRenderer.DrawText(g, "Values to paste", fHead, new Rectangle(copyCard.X + S(16), copyCard.Y + S(10), w - S(32), S(20)), Theme.Text, Ux.L);
                bool showCopied = Environment.TickCount < copiedUntilMs;
                foreach (var cb in copyBoxes)
                {
                    var item = cb.Item1;
                    var row = cb.Item2;
                    int vh = cb.Item3;
                    TextRenderer.DrawText(g, item.Item2, fSmall, new Rectangle(row.X, row.Y, row.Width - S(78), S(18)), Theme.Sub, Ux.L);
                    var valRect = new Rectangle(row.X, row.Y + S(20), row.Width - S(78), vh + S(10));
                    Surface.DrawRecessedField(g, valRect, S(7), s);
                    TextRenderer.DrawText(g, item.Item3, fMono, new Rectangle(valRect.X + S(8), valRect.Y + S(5), valRect.Width - S(16), vh + S(2)), Theme.Text, WrapFlags);
                    var btnRect = hits[item.Item1];
                    bool isCopied = showCopied && copiedKey == item.Item1;
                    DrawPillButton(g, btnRect, isCopied ? "Copied" : "Copy", isCopied, hover == item.Item1);
                }
                y = copyCard.Bottom + S(10);

                // 3. Numbered steps card
                int stepsTop = y;
                int sy = y + S(34);
                var stepRects = new List<Tuple<int, Rectangle>>();
                for (int i = 0; i < steps.Length; i++)
                {
                    int sh = Math.Max(S(24), WrapH(steps[i], fBody, w - S(64)));
                    stepRects.Add(Tuple.Create(i + 1, new Rectangle(pad + S(16), sy, w - S(32), sh)));
                    sy += sh + S(10);
                }
                var stepsCard = new Rectangle(pad, stepsTop, w, sy - stepsTop + S(8));
                DrawCard(g, stepsCard, border);
                TextRenderer.DrawText(g, "Steps", fHead, new Rectangle(stepsCard.X + S(16), stepsCard.Y + S(10), w - S(32), S(20)), Theme.Text, Ux.L);
                foreach (var sr in stepRects)
                {
                    var r = sr.Item2;
                    var badge = new Rectangle(r.X, r.Y + S(1), S(22), S(22));
                    Theme.Fill(g, badge, Theme.AccentSoft, badge.Height / 2f);
                    TextRenderer.DrawText(g, sr.Item1.ToString(), fBold, badge, Theme.Accent, Ux.C);
                    TextRenderer.DrawText(g, steps[sr.Item1 - 1], fBody, new Rectangle(r.X + S(32), r.Y, r.Width - S(32), r.Height + S(2)), Theme.Text, WrapFlags);
                }
                y = stepsCard.Bottom + S(10);

                // 4. Common fixes card
                int fixTop = y;
                int fy = y + S(34);
                var fixRects = new List<Tuple<string, Rectangle>>();
                foreach (var fx in fixes)
                {
                    int fh = Math.Max(S(20), WrapH(fx, fSmall, w - S(48)));
                    fixRects.Add(Tuple.Create(fx, new Rectangle(pad + S(16), fy, w - S(32), fh)));
                    fy += fh + S(8);
                }
                var fixCard = new Rectangle(pad, fixTop, w, fy - fixTop + S(10));
                DrawCard(g, fixCard, border);
                TextRenderer.DrawText(g, "Common fixes", fHead, new Rectangle(fixCard.X + S(16), fixCard.Y + S(10), w - S(32), S(20)), Theme.Text, Ux.L);
                foreach (var fr in fixRects)
                {
                    var r = fr.Item2;
                    Theme.Disc(g, new PointF(r.X + S(5), r.Y + S(8)), S(2.5f), Theme.Accent);
                    TextRenderer.DrawText(g, fr.Item1, fSmall, new Rectangle(r.X + S(16), r.Y, r.Width - S(16), r.Height + S(2)), Theme.Sub, WrapFlags);
                }

                if (contentHeight > sa.Height) sc.DrawBar(g);
                g.ResetClip();

                // Fixed header
                using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, 0, Width, sa.Y);
                if (Theme.Hairline != Color.Empty)
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using (var pen = new Pen(Theme.Hairline)) g.DrawLine(pen, 0, sa.Y - 1, Width, sa.Y - 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                TextRenderer.DrawText(g, f.Text, fTitle, new Rectangle(S(18), S(14), Width - S(118), S(28)), Theme.Text, Ux.L);
                DrawPillButton(g, hits["close"], "Close", false, hover == "close");
            }

            void DrawCard(Graphics g, Rectangle r, Color border)
            {
                Surface.DrawElevatedCard(g, r, S(10), s);
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), border, S(10), Math.Max(1, s));
            }

            void DrawPillButton(Graphics g, Rectangle r, string text, bool primary, bool hot)
            {
                Color bg = primary ? (hot ? Theme.AccentHover : Theme.Accent) : (hot ? Theme.CardHover : Theme.CardHi);
                Theme.Fill(g, r, bg, S(7));
                if (!primary && Theme.Hairline != Color.Empty)
                    Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, S(7), Math.Max(1, s));
                TextRenderer.DrawText(g, text, fBold, r, primary ? Theme.Ink : Theme.Text, Ux.C);
            }

            string HitAt(Point p)
            {
                Measure();
                if (hits.TryGetValue("close", out var cl) && cl.Contains(p)) return "close";
                if (p.Y < ScrollArea.Y) return null;
                foreach (var kv in hits)
                    if (kv.Key != "close" && kv.Value.Contains(p)) return kv.Key;
                return null;
            }

            public void Press(string key)
            {
                if (key == "close") { f.Close(); return; }
                if (key == "open:dev") { Log.Safe(() => Process.Start(new ProcessStartInfo(devUrl) { UseShellExecute = true })); return; }
                var item = copyItems.FirstOrDefault(x => x.Item1 == key);
                if (item != null)
                {
                    Log.Safe(() => { if (f.copyOverride != null) f.copyOverride(item.Item3); else Clipboard.SetText(item.Item3); });
                    copiedKey = key;
                    copiedUntilMs = Environment.TickCount + 1500;
                    Invalidate();
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (sc.MouseMove(e)) { hover = null; Cursor = Cursors.Default; return; }
                string h = HitAt(e.Location);
                if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (sc.MouseDown(e)) return;
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (sc.MouseUp(e)) return;
                if (e.Button == MouseButtons.Left)
                {
                    string h = HitAt(e.Location);
                    if (h != null) Press(h);
                }
            }

            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != null) { hover = null; Invalidate(); } }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                if (e is HandledMouseEventArgs hm) hm.Handled = true;
                Measure();
                sc.Wheel(e.Delta, S(70));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { sc.Dispose(); fTitle?.Dispose(); fHead?.Dispose(); fBody?.Dispose(); fSmall?.Dispose(); fBold?.Dispose(); fMono?.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }

    // Modern dark/OLED dialog for configuring the Discord Application ID (matches TrackerConnectForm).
    sealed class DiscordSetupForm : Form
    {
        const int FormW = 456, FormH = 264;
        const string DevUrl = "https://discord.com/developers/applications";

        float s;
        readonly TextBox idBox;
        readonly FlatBtn cancelBtn, saveBtn;
        Font fTitle, fSub, fLabel, fInput, fSmall;
        Rectangle cardRect, linkRect, idRect;
        bool linkHover;

        public string ClientId => (idBox.Text ?? "").Trim();

        public DiscordSetupForm(float scale, string currentId)
        {
            s = scale > 0.25f ? scale : Dpi.Primary;
            Text = "Discord setup";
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

            string val = currentId ?? "";
            idBox = TextInputs.Enhance(new TextBox
            {
                Text = val,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.CardSoft,
                ForeColor = Theme.Text,
                Font = fInput,
                Visible = val.Length > 0,
            });
            idBox.GotFocus += (o, e) => { idBox.Visible = true; Invalidate(); };
            idBox.LostFocus += (o, e) => { if (idBox.Text.Length == 0) idBox.Visible = false; Invalidate(); };
            idBox.TextChanged += (o, e) =>
            {
                if (idBox.Text.Length > 0 && !idBox.Visible) idBox.Visible = true;
                UpdateSave();
                Invalidate();
            };

            cancelBtn = new FlatBtn("Cancel", s) { BackColor = Theme.Bg };
            cancelBtn.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };

            saveBtn = new FlatBtn("Save", s, true) { BackColor = Theme.Bg };
            saveBtn.Click += (o, e) => Accept();

            Controls.AddRange(new Control[] { idBox, cancelBtn, saveBtn });
            ClientSize = new Size(S(FormW), S(FormH));
            LayoutControls();
            UpdateSave();
        }

        int S(float v) => (int)Math.Round(v * s);

        void BuildFonts()
        {
            var o1 = fTitle; var o2 = fSub; var o3 = fLabel; var o4 = fInput; var o5 = fSmall;
            fTitle = Theme.UiSemi(13f, s);
            fSub = Theme.Ui(8.75f, s);
            fLabel = Theme.UiSemi(9.25f, s);
            fInput = Theme.Ui(9.5f, s);
            fSmall = Theme.Ui(8.5f, s);
            o1?.Dispose(); o2?.Dispose(); o3?.Dispose(); o4?.Dispose(); o5?.Dispose();
            if (idBox != null) idBox.Font = fInput;
        }

        void UpdateSave() => saveBtn.Enabled = ClientId.Length > 0;

        void Accept()
        {
            if (ClientId.Length == 0) { idBox.Visible = true; idBox.Focus(); Invalidate(); return; }
            DialogResult = DialogResult.OK;
            Close();
        }

        void LayoutControls()
        {
            int pad = S(20), w = ClientSize.Width - pad * 2;
            cardRect = new Rectangle(pad, S(68), w, S(124));
            int cx = cardRect.X + S(16), cw = cardRect.Width - S(32);
            linkRect = new Rectangle(cx, cardRect.Y + S(34), cw, S(20));
            idRect = new Rectangle(cx, cardRect.Y + S(74), cw, S(34));
            int bh = idBox.PreferredHeight;
            idBox.SetBounds(idRect.X + S(12), idRect.Y + (idRect.Height - bh) / 2, Math.Max(S(40), idRect.Width - S(24)), bh);

            int fy = cardRect.Bottom + S(18);
            saveBtn.Size = new Size(S(88), S(34));
            saveBtn.Location = new Point(ClientSize.Width - pad - saveBtn.Width, fy);
            cancelBtn.Size = new Size(S(88), S(34));
            cancelBtn.Location = new Point(saveBtn.Left - S(10) - cancelBtn.Width, fy);
        }

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            cancelBtn.SetScale(s);
            saveBtn.SetScale(s);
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            idBox.Visible = true;
            idBox.Focus();
            idBox.SelectAll();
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
            if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
            if (keyData == Keys.Enter && idBox.Focused) { Accept(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool on = linkRect.Contains(e.Location);
            if (on != linkHover) { linkHover = on; Cursor = on ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (linkHover) { linkHover = false; Cursor = Cursors.Default; Invalidate(); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (idRect.Contains(e.Location)) { idBox.Visible = true; idBox.Focus(); Invalidate(); }
            else if (linkRect.Contains(e.Location)) Log.Safe(() => Process.Start(new ProcessStartInfo(DevUrl) { UseShellExecute = true }));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            int pad = S(20), w = ClientSize.Width - pad * 2;
            TextRenderer.DrawText(g, "Discord setup", fTitle, new Rectangle(pad, S(14), w, S(24)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, "Show what you're watching on your Discord profile", fSub, new Rectangle(pad, S(39), w, S(18)), Theme.Dim, Ux.L);

            Surface.DrawElevatedCard(g, cardRect, S(10), s);
            Theme.Stroke(g, new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1, cardRect.Height - 1),
                Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));

            int cx = cardRect.X + S(16), cw = cardRect.Width - S(32);
            TextRenderer.DrawText(g, "Create an application in the Discord Developer Portal:", fLabel, new Rectangle(cx, cardRect.Y + S(14), cw, S(20)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, DevUrl, fSmall, linkRect, linkHover ? Theme.AccentHover : Theme.Accent, Ux.L);
            if (linkHover)
            {
                int lw = Math.Min(linkRect.Width, TextRenderer.MeasureText(DevUrl, fSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width);
                using (var pen = new Pen(Theme.AccentHover, Math.Max(1, s)))
                    g.DrawLine(pen, linkRect.X, linkRect.Bottom - S(2), linkRect.X + lw, linkRect.Bottom - S(2));
            }

            var idSr = new RectangleF(idRect.X + 0.5f, idRect.Y + 0.5f, idRect.Width - 1, idRect.Height - 1);
            Surface.DrawRecessedField(g, idRect, S(8), s);
            Theme.Stroke(g, idSr, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8), Math.Max(1, s));
            float idFocusT = TextInputs.FocusAmount(idBox);
            if (idFocusT > 0.01f) Theme.DrawFocusRing(g, idSr, S(8), idFocusT, s);
            if (idBox.Text.Length == 0 && !idBox.Focused)
                TextRenderer.DrawText(g, "Paste your Discord Application ID", fSmall, new Rectangle(idRect.X + S(12), idRect.Y, idRect.Width - S(24), idRect.Height), Theme.Dim, Ux.L);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle?.Dispose(); fSub?.Dispose(); fLabel?.Dispose(); fInput?.Dispose(); fSmall?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
