using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Atmospheric "No media" welcome screen:
    // whisper-soft radial accent ambient glow behind an elevated Blend emblem, refined typography,
    // luminous-gradient "Browse" pill (with ambient hover bloom + spring press compression),
    // frosted-glass secondary "Stream" button, and either quiet muted shortcut hints or a refined
    // "Recently played" horizontal card strip below.
    // Non-selectable so keyboard keys never accidentally trigger the file picker.
    sealed class EmptyView : Control
    {
        float s;
        Font fTitle, fSub, fBtn, fKey, fSecHead, fCardTitle, fCardMeta, fClose;
        bool hoverBtn, pressedBtn, hoverStream, pressedStream, hoverClear, pressedClear, captionDown;
        float browseHoverT, browsePressT, streamHoverT, streamPressT;
        int hoverCard = -1, hoverRemove = -1, pressedCard = -1, pressedRemove = -1;
        Point captionOrigin;

        readonly List<RecentMediaEntry> recentItems = new List<RecentMediaEntry>();
        readonly Dictionary<string, Bitmap> recentThumbs = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public bool Fullscreen, Maximized, Mini, ShowStream;
        public bool ShowRecentlyPlayed = true;
        public bool ShowRecentlyPlayedThumbs = true;

        public event Action BrowseClicked, StreamClicked;
        public event Action<string> RecentClicked, RecentRemoveClicked;
        public event Action RecentClearClicked;
        public event Action<string, Point> RecentContextMenuWanted;
        public event Action<int> TopSizeMove;
        public event Action TopMaximize;
        public event Action<Point> TopSystemMenu, ContextMenuWanted;

        public EmptyView(float scale)
        {
            s = scale;
            TabStop = false;
            AllowDrop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            BuildFonts();
        }

        void BuildFonts()
        {
            fTitle?.Dispose();
            fSub?.Dispose();
            fBtn?.Dispose();
            fKey?.Dispose();
            fSecHead?.Dispose();
            fCardTitle?.Dispose();
            fCardMeta?.Dispose();
            fClose?.Dispose();
            fTitle = Theme.UiSemi(16f, s);
            fSub = Theme.Ui(9.75f, s);
            fBtn = Theme.UiSemi(10f, s);
            fKey = Theme.Ui(8.25f, s);
            fSecHead = Theme.UiSemi(9.25f, s);
            fCardTitle = Theme.UiSemi(8.75f, s);
            fCardMeta = Theme.Ui(7.75f, s);
            fClose = Theme.UiSemi(8.75f, s);
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            BuildFonts();
            Invalidate();
        }

        public void SetRecentItems(IReadOnlyList<RecentMediaEntry> items)
        {
            recentItems.Clear();
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (items != null)
            {
                foreach (var it in items)
                {
                    if (it == null || string.IsNullOrEmpty(it.Path)) continue;
                    recentItems.Add(it.Clone());
                    keep.Add(it.Path);
                }
            }
            var drop = new List<string>();
            foreach (var k in recentThumbs.Keys)
                if (!keep.Contains(k)) drop.Add(k);
            foreach (var k in drop)
            {
                try { recentThumbs[k]?.Dispose(); } catch { }
                recentThumbs.Remove(k);
            }
            if (hoverCard >= recentItems.Count) hoverCard = -1;
            if (hoverRemove >= recentItems.Count) hoverRemove = -1;
            if (pressedCard >= recentItems.Count) pressedCard = -1;
            if (pressedRemove >= recentItems.Count) pressedRemove = -1;
            Invalidate();
        }

        public void SetRecentThumb(string path, Bitmap bmp)
        {
            if (string.IsNullOrEmpty(path)) { bmp?.Dispose(); return; }
            if (recentThumbs.TryGetValue(path, out var old))
            {
                if (ReferenceEquals(old, bmp)) return;
                try { old?.Dispose(); } catch { }
            }
            if (bmp == null) recentThumbs.Remove(path);
            else recentThumbs[path] = bmp;
            Invalidate();
        }

        public bool HasThumbFor(string path) => !string.IsNullOrEmpty(path) && recentThumbs.ContainsKey(path);

        int S(float v) => (int)Math.Round(v * s);
        bool Compact => Height < S(320) || Width < S(460);

        struct StripLayout
        {
            public bool Show;
            public bool TextOnly;
            public Rectangle StripRect;
            public Rectangle HeaderRect;
            public Rectangle ClearRect;
            public Rectangle[] Cards;
            public Rectangle[] Thumbs;
            public Rectangle[] Removes;
        }

        bool CanShowRecentStrip => ShowRecentlyPlayed && recentItems.Count > 0 && !Compact &&
            (ShowRecentlyPlayedThumbs ? (Height >= S(450) && Width >= S(520)) : (Height >= S(380) && Width >= S(460)));

        int ButtonRowY
        {
            get
            {
                if (Compact) return Height / 2 + S(6);
                if (CanShowRecentStrip)
                {
                    int heroY = (int)Math.Round(Height * (ShowRecentlyPlayedThumbs ? 0.40 : 0.44)) + S(6);
                    int minY = S(TopBar.BarHeight + 162);
                    int maxY = Height - S(ShowRecentlyPlayedThumbs ? 236 : 148);
                    return Math.Max(minY, Math.Min(maxY, heroY));
                }
                return Height / 2 + S(32);
            }
        }

        public Rectangle BrowseRect
        {
            get
            {
                int bw = S(132), bh = S(38);
                int by = ButtonRowY;
                if (!ShowStream) return new Rectangle((Width - bw) / 2, by, bw, bh);
                int sw = S(118), gap = S(12), total = bw + gap + sw;
                return new Rectangle((Width - total) / 2, by, bw, bh);
            }
        }

        public Rectangle StreamRect
        {
            get
            {
                if (!ShowStream) return Rectangle.Empty;
                var br = BrowseRect;
                return new Rectangle(br.Right + S(12), br.Y, S(118), br.Height);
            }
        }

        StripLayout ComputeStripLayout()
        {
            var empty = new StripLayout { Show = false, Cards = new Rectangle[0], Thumbs = new Rectangle[0], Removes = new Rectangle[0] };
            if (!CanShowRecentStrip) return empty;

            int sidePad = S(36);
            int availW = Math.Min(S(980), Width - sidePad * 2);
            if (availW < S(220)) return empty;

            bool textOnly = !ShowRecentlyPlayedThumbs;
            int gap = S(textOnly ? 10 : 12);
            int minCardW = S(148);
            int maxCardW = S(textOnly ? 210 : 196);
            int maxFit = Math.Min(5, (availW + gap) / (minCardW + gap));
            int count = Math.Min(recentItems.Count, maxFit);
            if (count <= 0) return empty;

            // Compute balanced card width for the visible row (prefer up to 4-5 cards cleanly centered)
            int cardW = Math.Min(maxCardW, (availW - gap * (count - 1)) / count);
            if (cardW < minCardW) return empty;
            int thumbH = textOnly ? 0 : (int)Math.Round(cardW * 9.0 / 16.0);
            int footerH = S(textOnly ? 48 : 42);
            int cardH = thumbH + footerH;

            int headerH = S(22);
            int headerGap = S(10);
            int totalH = headerH + headerGap + cardH;

            var br = BrowseRect;
            int minTop = br.Bottom + S(26);
            int maxTop = Height - totalH - S(22);
            if (maxTop < minTop - S(6)) return empty;

            int stripTop = Math.Min(maxTop, minTop + Math.Max(0, (maxTop - minTop) / 3));
            int rowW = count * cardW + (count - 1) * gap;
            int stripW = Math.Max(rowW, Math.Min(availW, S(420)));
            int stripX = (Width - stripW) / 2;
            int cardsX = (Width - rowW) / 2;

            var headerRect = new Rectangle(stripX, stripTop, stripW, headerH);
            int clearW = S(44);
            var clearRect = new Rectangle(headerRect.Right - clearW, headerRect.Y, clearW, headerH);

            var cards = new Rectangle[count];
            var thumbs = new Rectangle[count];
            var removes = new Rectangle[count];
            int cardsY = headerRect.Bottom + headerGap;
            int rmSize = S(20);
            int rmPad = S(6);

            for (int i = 0; i < count; i++)
            {
                int cx = cardsX + i * (cardW + gap);
                cards[i] = new Rectangle(cx, cardsY, cardW, cardH);
                thumbs[i] = textOnly ? Rectangle.Empty : new Rectangle(cx, cardsY, cardW, thumbH);
                removes[i] = textOnly
                    ? new Rectangle(cx + cardW - rmSize - S(7), cardsY + (cardH - rmSize) / 2, rmSize, rmSize)
                    : new Rectangle(cx + cardW - rmSize - rmPad, cardsY + rmPad, rmSize, rmSize);
            }

            return new StripLayout
            {
                Show = true,
                TextOnly = textOnly,
                StripRect = new Rectangle(stripX, stripTop, stripW, totalH),
                HeaderRect = headerRect,
                ClearRect = clearRect,
                Cards = cards,
                Thumbs = thumbs,
                Removes = removes,
            };
        }

        // Test & layout inspection helpers
        public bool ShowsRecentStrip => ComputeStripLayout().Show;
        public bool IsRecentStripTextOnly => ComputeStripLayout().TextOnly;
        public int VisibleRecentCardCount => ComputeStripLayout().Cards.Length;
        public Rectangle RecentClearRectForTest => ComputeStripLayout().ClearRect;
        public Rectangle RecentCardRectForTest(int index)
        {
            var sl = ComputeStripLayout();
            return sl.Show && index >= 0 && index < sl.Cards.Length ? sl.Cards[index] : Rectangle.Empty;
        }
        public Rectangle RecentRemoveRectForTest(int index)
        {
            var sl = ComputeStripLayout();
            return sl.Show && index >= 0 && index < sl.Removes.Length ? sl.Removes[index] : Rectangle.Empty;
        }
        public int HitTestRecentCard(Point p)
        {
            var sl = ComputeStripLayout();
            if (!sl.Show) return -1;
            for (int i = 0; i < sl.Cards.Length; i++)
                if (sl.Cards[i].Contains(p)) return i;
            return -1;
        }
        public int HitTestRecentRemove(Point p)
        {
            var sl = ComputeStripLayout();
            if (!sl.Show) return -1;
            for (int i = 0; i < sl.Removes.Length; i++)
                if (sl.Removes[i].Contains(p)) return i;
            return -1;
        }

        int TopEdgeAt(Point p)
        {
            if (Maximized || Fullscreen || p.Y >= S(6)) return 0;
            return p.X < S(8) ? Native.HTTOPLEFT : p.X >= Width - S(8) ? Native.HTTOPRIGHT : Native.HTTOP;
        }

        bool InTopStrip(Point p) => p.Y >= 0 && p.Y < S(TopBar.BarHeight);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Theme.Bg);

            bool compact = Compact;
            var br = BrowseRect;
            float cx = Width * 0.5f;

            // 1. Whisper-soft radial accent ambient glow centered behind the Blend emblem
            float emblemSize = compact ? S(40) : S(62);
            float emblemTop = compact ? br.Top - S(78) : br.Top - S(148);
            var emblemRect = new RectangleF(cx - emblemSize * 0.5f, emblemTop, emblemSize, emblemSize);
            var glowCenter = new PointF(cx, emblemRect.Y + emblemRect.Height * 0.65f);

            byte ambientAlpha = Theme.Mode == ThemeMode.Oled ? (byte)22 : (byte)32;
            Surface.DrawAmbientBloom(g, glowCenter, S(compact ? 140 : 250), S(compact ? 100 : 175), Theme.Accent, ambientAlpha);

            // 2. Elevated Blend logo emblem with soft multi-pass shadow + subtle specular catch-light
            float emblemRad = emblemSize * Logo.TileRadius / 100f;
            Surface.DrawFeatheredShadow(g, emblemRect, emblemRad, S(16), S(6), 1.0f);
            Logo.Draw(g, emblemRect);
            Surface.DrawSpecularRim(g, emblemRect, emblemRad,
                Color.FromArgb(58, 255, 255, 255),
                Color.FromArgb(12, 255, 255, 255),
                Math.Max(1f, 0.95f * s));

            // 3. Refined title & subtitle typography
            int titleTop = (int)Math.Round(emblemRect.Bottom) + S(compact ? 8 : 16);
            var titleRect = new RectangleF(S(24), titleTop, Math.Max(S(100), Width - S(48)), S(28));
            Surface.DrawText(g, "No media", fTitle, titleRect, Theme.Text, Ux.C);

            if (!compact)
            {
                var subRect = new RectangleF(S(24), titleTop + S(29), Math.Max(S(100), Width - S(48)), S(22));
                string subText = Width < S(560) ? "or drop a video here" : "Drop a video or subtitle file anywhere to start playing";
                Surface.DrawText(g, subText, fSub, subRect, Theme.Sub, Ux.C);
            }

            // 4. Luminous-gradient "Browse" pill button with soft ambient hover bloom + spring press compression
            float bHov = Motion.Clamp01(browseHoverT);
            float bPrs = Motion.Clamp01(browsePressT);
            float bScale = 1f - 0.025f * bPrs;
            float bSettle = bPrs * 1.0f * s;
            float bwScaled = br.Width * bScale, bhScaled = br.Height * bScale;
            var brAnim = new RectangleF(br.X + (br.Width - bwScaled) * 0.5f, br.Y + (br.Height - bhScaled) * 0.5f + bSettle, bwScaled, bhScaled);
            float brRad = brAnim.Height * 0.5f;

            byte btnBloomA = (byte)Math.Round(Motion.Lerp(18f, 44f, bHov) * (1f - 0.3f * bPrs));
            Surface.DrawAmbientBloom(g, new PointF(brAnim.X + brAnim.Width * 0.5f, brAnim.Y + brAnim.Height * 0.55f),
                brAnim.Width * 0.82f, brAnim.Height * 1.15f, Theme.Accent, btnBloomA);
            Surface.DrawFeatheredShadow(g, brAnim, brRad, S(10), S(3.5f), 0.75f);
            Surface.DrawPrimaryAccent(g, brAnim, brRad, bHov, bPrs, s, specularRim: true);
            Surface.DrawText(g, "Browse", fBtn, brAnim, Theme.Ink, Ux.C);

            // 5. Frosted-glass secondary "Stream" button (when enabled)
            if (ShowStream)
            {
                var sr = StreamRect;
                float sHov = Motion.Clamp01(streamHoverT);
                float sPrs = Motion.Clamp01(streamPressT);
                float sScale = 1f - 0.025f * sPrs;
                float sSettle = sPrs * 1.0f * s;
                float swScaled = sr.Width * sScale, shScaled = sr.Height * sScale;
                var srAnim = new RectangleF(sr.X + (sr.Width - swScaled) * 0.5f, sr.Y + (sr.Height - shScaled) * 0.5f + sSettle, swScaled, shScaled);
                float srRad = srAnim.Height * 0.5f;

                Surface.DrawFeatheredShadow(g, srAnim, srRad, S(10), S(3.5f), 0.7f);
                Surface.DrawFrostedPill(g, srAnim, srRad, sHov, sPrs, s, baseAlpha: 215);
                Surface.DrawText(g, "Stream", fBtn, srAnim, Theme.Text, Ux.C);
            }

            // 6. Recently played strip OR quiet muted shortcut hints below
            var sl = ComputeStripLayout();
            if (sl.Show)
            {
                DrawRecentStrip(g, sl);
            }
            else if (!compact && Height >= S(380) && Width >= S(480))
            {
                DrawShortcutHints(g, br.Bottom + S(26));
            }
            else if (compact)
            {
                var hintRect = new RectangleF(S(16), br.Bottom + S(8), Math.Max(S(80), Width - S(32)), S(20));
                Surface.DrawText(g, "or drop a video here", fKey, hintRect, Theme.Dim, Ux.C);
            }
        }

        void DrawRecentStrip(Graphics g, StripLayout sl)
        {
            // Header row: "Recently played" on left, subtle "Space to resume" + clickable "Clear" on right
            Surface.DrawText(g, "Recently played", fSecHead, sl.HeaderRect, Theme.Sub, Ux.L);

            Color clearCol = pressedClear ? Theme.Accent : hoverClear ? Theme.Text : Theme.Sub;
            Surface.DrawText(g, "Clear", fKey, sl.ClearRect, clearCol, Ux.R);

            var hintRect = new RectangleF(sl.HeaderRect.X + S(130), sl.HeaderRect.Y, Math.Max(0, sl.ClearRect.Left - sl.HeaderRect.X - S(142)), sl.HeaderRect.Height);
            if (hintRect.Width > S(90))
                Surface.DrawText(g, "Space to resume", fKey, hintRect, Theme.Dim, Ux.R);

            float cardRad = S(9);
            Color cardBg = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(255, 16, 16, 20) : Theme.Card;
            Color cardBgHover = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(255, 22, 23, 29) : Theme.CardHover;
            Color thumbPlaceholder = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(255, 10, 10, 13) : Color.FromArgb(255, 22, 23, 27);

            for (int i = 0; i < sl.Cards.Length; i++)
            {
                var entry = recentItems[i];
                var card = sl.Cards[i];
                var thumb = sl.Thumbs[i];
                var rm = sl.Removes[i];
                bool isHov = hoverCard == i;
                bool isPrs = pressedCard == i;
                float lift = isHov && !isPrs ? -1.5f * s : 0f;
                var cardF = new RectangleF(card.X, card.Y + lift, card.Width, card.Height);
                var thumbF = new RectangleF(thumb.X, thumb.Y + lift, thumb.Width, thumb.Height);

                if (isHov)
                {
                    Surface.DrawAmbientBloom(g, new PointF(cardF.X + cardF.Width * 0.5f, cardF.Y + cardF.Height * 0.5f),
                        cardF.Width * 0.65f, cardF.Height * 0.65f, Theme.Accent, Theme.Mode == ThemeMode.Oled ? (byte)20 : (byte)28);
                    Surface.DrawFeatheredShadow(g, cardF, cardRad, S(9), S(3f), 0.7f);
                }

                Theme.Fill(g, cardF, isHov ? cardBgHover : cardBg, cardRad);

                if (sl.TextOnly)
                {
                    // Slim 2px accent progress bar clipped cleanly along the bottom edge of the pill/card
                    if (entry.Duration > 0 && entry.Position > 0)
                    {
                        var prevClip = g.Clip;
                        using (var cardPath = Theme.Round(cardF, cardRad))
                        {
                            g.SetClip(cardPath);
                            float frac = Math.Max(0.02f, Math.Min(1f, (float)(entry.Position / entry.Duration)));
                            float barH = Math.Max(2f, 2f * s);
                            var trackR = new RectangleF(cardF.X, cardF.Bottom - barH, cardF.Width, barH);
                            g.FillRectangle(Theme.Brush(Color.FromArgb(90, 0, 0, 0)), trackR);
                            var fillR = new RectangleF(cardF.X, cardF.Bottom - barH, Math.Max(barH, cardF.Width * frac), barH);
                            g.FillRectangle(Theme.Brush(Theme.Accent), fillR);
                        }
                        g.Clip = prevClip;
                    }

                    int padX = S(10);
                    int rightReserve = isHov ? (rm.Width + S(12)) : padX;
                    int textW = Math.Max(16, card.Width - padX - rightReserve);
                    int liftI = (int)Math.Round(lift);
                    var titleR = new Rectangle(card.X + padX, card.Y + liftI + S(7), textW, S(17));
                    MixedText.Draw(g, string.IsNullOrWhiteSpace(entry.Title) ? RecentMediaStore.DefaultTitle(entry.Path) : entry.Title, fCardTitle, titleR, Theme.Text);

                    string meta = FormatTimeBadge(entry.Position, entry.Duration);
                    if (meta.Length > 0)
                    {
                        var metaR = new RectangleF(card.X + padX, titleR.Bottom + S(2), textW, S(15));
                        Surface.DrawText(g, meta, fCardMeta, metaR, Theme.Dim, Ux.L);
                    }

                    if (isHov)
                    {
                        var rmF = new RectangleF(rm.X, rm.Y + lift, rm.Width, rm.Height);
                        bool rmHot = hoverRemove == i;
                        Color rmBg = rmHot ? Color.FromArgb(225, Theme.CloseRed) : Color.FromArgb(175, 16, 16, 20);
                        Theme.Fill(g, rmF, rmBg, rmF.Height * 0.5f);
                        Surface.DrawText(g, "\u00D7", fClose, new RectangleF(rmF.X, rmF.Y - 0.5f * s, rmF.Width, rmF.Height), Color.White, Ux.C);
                    }
                }
                else
                {
                    // Thumbnail clipped to card's rounded top corners
                    var prevClip = g.Clip;
                    using (var cardPath = Theme.Round(cardF, cardRad))
                    using (var thumbClip = new Region(cardPath))
                    {
                        thumbClip.Intersect(thumbF);
                        g.Clip = thumbClip;

                        if (recentThumbs.TryGetValue(entry.Path, out var bmp) && bmp != null)
                        {
                            DrawCoverImage(g, bmp, thumbF);
                        }
                        else
                        {
                            g.FillRectangle(Theme.Brush(thumbPlaceholder), thumbF);
                            DrawPlayPlaceholderGlyph(g, thumbF, isHov ? Theme.Sub : Theme.Dim);
                        }

                        // Slim 2.5px accent progress bar along the bottom edge of the thumbnail
                        if (entry.Duration > 0 && entry.Position > 0)
                        {
                            float frac = Math.Max(0.02f, Math.Min(1f, (float)(entry.Position / entry.Duration)));
                            float barH = Math.Max(2f, 2.5f * s);
                            var trackR = new RectangleF(thumbF.X, thumbF.Bottom - barH, thumbF.Width, barH);
                            g.FillRectangle(Theme.Brush(Color.FromArgb(135, 0, 0, 0)), trackR);
                            var fillR = new RectangleF(thumbF.X, thumbF.Bottom - barH, Math.Max(barH, thumbF.Width * frac), barH);
                            g.FillRectangle(Theme.Brush(Theme.Accent), fillR);
                        }
                    }
                    g.Clip = prevClip;

                    // Subtle hover x button in top-right corner of thumbnail
                    if (isHov)
                    {
                        var rmF = new RectangleF(rm.X, rm.Y + lift, rm.Width, rm.Height);
                        bool rmHot = hoverRemove == i;
                        Color rmBg = rmHot ? Color.FromArgb(225, Theme.CloseRed) : Color.FromArgb(175, 16, 16, 20);
                        Theme.Fill(g, rmF, rmBg, rmF.Height * 0.5f);
                        Surface.DrawText(g, "\u00D7", fClose, new RectangleF(rmF.X, rmF.Y - 0.5f * s, rmF.Width, rmF.Height), Color.White, Ux.C);
                    }

                    // Footer: 1-line Arabic+Latin safe ellipsized title + muted time badge
                    int padX = S(8);
                    var titleR = new Rectangle(card.X + padX, (int)Math.Round(thumbF.Bottom) + S(5), Math.Max(16, card.Width - padX * 2), S(17));
                    MixedText.Draw(g, string.IsNullOrWhiteSpace(entry.Title) ? RecentMediaStore.DefaultTitle(entry.Path) : entry.Title, fCardTitle, titleR, Theme.Text);

                    string meta = FormatTimeBadge(entry.Position, entry.Duration);
                    if (meta.Length > 0)
                    {
                        var metaR = new RectangleF(card.X + padX, titleR.Bottom + S(1), Math.Max(16, card.Width - padX * 2), S(15));
                        Surface.DrawText(g, meta, fCardMeta, metaR, Theme.Dim, Ux.L);
                    }
                }

                // Border rim
                Color rim = isHov ? Color.FromArgb(135, Theme.Accent) : Theme.Border;
                Theme.Stroke(g, new RectangleF(cardF.X + 0.5f, cardF.Y + 0.5f, cardF.Width - 1f, cardF.Height - 1f), rim, cardRad, 1f);
            }
        }

        static string FormatTimeBadge(double pos, double dur)
        {
            if (dur > 0 && pos >= 1) return BottomBar.Time(pos) + " / " + BottomBar.Time(dur);
            if (dur > 0) return BottomBar.Time(dur);
            if (pos >= 1) return BottomBar.Time(pos);
            return "";
        }

        static void DrawCoverImage(Graphics g, Image img, RectangleF dst)
        {
            double srcAspect = img.Width / (double)Math.Max(1, img.Height);
            double dstAspect = dst.Width / Math.Max(1.0, dst.Height);
            RectangleF src;
            if (srcAspect > dstAspect)
            {
                float cw = (float)(img.Height * dstAspect);
                src = new RectangleF((img.Width - cw) * 0.5f, 0, cw, img.Height);
            }
            else
            {
                float ch = (float)(img.Width / dstAspect);
                src = new RectangleF(0, (img.Height - ch) * 0.5f, img.Width, ch);
            }
            var prevMode = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, dst, src, GraphicsUnit.Pixel);
            g.InterpolationMode = prevMode;
        }

        void DrawPlayPlaceholderGlyph(Graphics g, RectangleF r, Color col)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            float sz = S(9);
            var pts = new[]
            {
                new PointF(cx - sz * 0.42f, cy - sz * 0.58f),
                new PointF(cx + sz * 0.62f, cy),
                new PointF(cx - sz * 0.42f, cy + sz * 0.58f),
            };
            g.FillPolygon(Theme.Brush(Color.FromArgb(140, col)), pts);
        }

        void DrawShortcutHints(Graphics g, int topY)
        {
            var items = ShowStream
                ? new[] { ("Ctrl+O", "Open"), ("Ctrl+V", "Paste stream"), ("Space", "Play / Pause") }
                : new[] { ("Ctrl+O", "Open file"), ("Space", "Play / Pause") };

            const TextFormatFlags MF = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int capPadX = S(14), capGap = S(6), groupGap = S(18), capH = S(21);
            int totalW = 0;
            var widths = new (int capW, int lblW)[items.Length];

            for (int i = 0; i < items.Length; i++)
            {
                int cw = TextRenderer.MeasureText(items[i].Item1, fKey, Size.Empty, MF).Width + capPadX;
                int lw = TextRenderer.MeasureText(items[i].Item2, fKey, Size.Empty, MF).Width + S(4);
                widths[i] = (cw, lw);
                totalW += cw + capGap + lw + (i < items.Length - 1 ? groupGap : 0);
            }

            if (totalW > Width - S(40)) return;
            float x = (Width - totalW) * 0.5f;
            Color capBg = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(220, 15, 15, 19) : Color.FromArgb(200, Theme.CardSoft);
            Color capRim = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(180, Theme.Border) : Color.FromArgb(140, Theme.Border);

            for (int i = 0; i < items.Length; i++)
            {
                var capRect = new RectangleF(x, topY, widths[i].capW, capH);
                Theme.Fill(g, capRect, capBg, S(5.5f));
                Theme.Stroke(g, new RectangleF(capRect.X + 0.5f, capRect.Y + 0.5f, capRect.Width - 1f, capRect.Height - 1f), capRim, S(5.5f), 1f);
                Surface.DrawText(g, items[i].Item1, fKey, capRect, Theme.Sub, Ux.C);

                x += widths[i].capW + capGap;
                var lblRect = new RectangleF(x, topY, widths[i].lblW, capH);
                Surface.DrawText(g, items[i].Item2, fKey, lblRect, Theme.Dim, Ux.L);
                x += widths[i].lblW + groupGap;
            }
        }

        void AnimateButtonStates()
        {
            Motion.To(this, "bHov", browseHoverT, hoverBtn ? 1f : 0f, Motion.HoverMs, v => { browseHoverT = v; Invalidate(); }, Motion.EaseOutQuint);
            Motion.SpringTo(this, "bPrs", browsePressT, pressedBtn ? 1f : 0f, v => { browsePressT = v; Invalidate(); }, naturalFreq: pressedBtn ? 46f : 38f, dampingRatio: 0.84f);
            Motion.To(this, "sHov", streamHoverT, hoverStream ? 1f : 0f, Motion.HoverMs, v => { streamHoverT = v; Invalidate(); }, Motion.EaseOutQuint);
            Motion.SpringTo(this, "sPrs", streamPressT, pressedStream ? 1f : 0f, v => { streamPressT = v; Invalidate(); }, naturalFreq: pressedStream ? 46f : 38f, dampingRatio: 0.84f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (captionDown)
            {
                if (Math.Abs(e.X - captionOrigin.X) > 3 || Math.Abs(e.Y - captionOrigin.Y) > 3)
                {
                    captionDown = false;
                    Capture = false;
                    if (!Fullscreen) TopSizeMove?.Invoke(Native.HTCAPTION);
                }
                return;
            }
            int edge = TopEdgeAt(e.Location);
            bool h = edge == 0 && BrowseRect.Contains(e.Location);
            bool hs = edge == 0 && ShowStream && StreamRect.Contains(e.Location);

            var sl = ComputeStripLayout();
            bool hc = edge == 0 && sl.Show && sl.ClearRect.Contains(e.Location);
            int hCard = -1, hRem = -1;
            if (edge == 0 && sl.Show)
            {
                for (int i = 0; i < sl.Cards.Length; i++)
                {
                    if (sl.Cards[i].Contains(e.Location))
                    {
                        hCard = i;
                        if (sl.Removes[i].Contains(e.Location)) hRem = i;
                        break;
                    }
                }
            }

            Cursor = edge == Native.HTTOPLEFT ? Cursors.SizeNWSE
                : edge == Native.HTTOPRIGHT ? Cursors.SizeNESW
                : edge == Native.HTTOP ? Cursors.SizeNS
                : (h || hs || hc || hCard >= 0) ? Cursors.Hand : Cursors.Default;

            bool btnChanged = h != hoverBtn || hs != hoverStream;
            if (btnChanged || hc != hoverClear || hCard != hoverCard || hRem != hoverRemove)
            {
                hoverBtn = h;
                hoverStream = hs;
                hoverClear = hc;
                hoverCard = hCard;
                hoverRemove = hRem;
                if (btnChanged) AnimateButtonStates();
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverBtn || pressedBtn || hoverStream || pressedStream || hoverClear || hoverCard >= 0 || hoverRemove >= 0)
            {
                hoverBtn = pressedBtn = hoverStream = pressedStream = hoverClear = false;
                hoverCard = hoverRemove = -1;
                AnimateButtonStates();
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                var pt = PointToScreen(e.Location);
                int rCard = HitTestRecentCard(e.Location);
                if (rCard >= 0 && rCard < recentItems.Count)
                {
                    RecentContextMenuWanted?.Invoke(recentItems[rCard].Path, pt);
                    return;
                }
                if (InTopStrip(e.Location)) TopSystemMenu?.Invoke(pt);
                else ContextMenuWanted?.Invoke(pt);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int edge = TopEdgeAt(e.Location);
            if (edge != 0) { if (!Fullscreen) TopSizeMove?.Invoke(edge); return; }
            if (BrowseRect.Contains(e.Location))
            {
                pressedBtn = true;
                Capture = true;
                AnimateButtonStates();
                Invalidate();
                return;
            }
            if (ShowStream && StreamRect.Contains(e.Location))
            {
                pressedStream = true;
                Capture = true;
                AnimateButtonStates();
                Invalidate();
                return;
            }
            var sl = ComputeStripLayout();
            if (sl.Show)
            {
                if (sl.ClearRect.Contains(e.Location))
                {
                    pressedClear = true;
                    Capture = true;
                    Invalidate();
                    return;
                }
                for (int i = 0; i < sl.Cards.Length; i++)
                {
                    if (sl.Cards[i].Contains(e.Location))
                    {
                        if (sl.Removes[i].Contains(e.Location)) pressedRemove = i;
                        else pressedCard = i;
                        Capture = true;
                        Invalidate();
                        return;
                    }
                }
            }
            if (InTopStrip(e.Location) && !Fullscreen)
            {
                if (e.Clicks >= 2) { if (!Mini) TopMaximize?.Invoke(); }
                else { captionDown = true; captionOrigin = e.Location; Capture = true; }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            captionDown = false;
            bool wasBtn = pressedBtn, wasStream = pressedStream, wasClear = pressedClear;
            int wasCard = pressedCard, wasRem = pressedRemove;
            pressedBtn = pressedStream = pressedClear = false;
            pressedCard = pressedRemove = -1;
            if (Capture) Capture = false;
            AnimateButtonStates();

            if (wasBtn)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && BrowseRect.Contains(e.Location))
                    BrowseClicked?.Invoke();
            }
            else if (wasStream)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && ShowStream && StreamRect.Contains(e.Location))
                    StreamClicked?.Invoke();
            }
            else if (wasClear)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && ComputeStripLayout().ClearRect.Contains(e.Location))
                    RecentClearClicked?.Invoke();
            }
            else if (wasRem >= 0)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && HitTestRecentRemove(e.Location) == wasRem && wasRem < recentItems.Count)
                    RecentRemoveClicked?.Invoke(recentItems[wasRem].Path);
            }
            else if (wasCard >= 0)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && HitTestRecentCard(e.Location) == wasCard && wasCard < recentItems.Count)
                    RecentClicked?.Invoke(recentItems[wasCard].Path);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                captionDown = false;
                if (pressedBtn || pressedStream || pressedClear || pressedCard >= 0 || pressedRemove >= 0)
                {
                    pressedBtn = pressedStream = pressedClear = false;
                    pressedCard = pressedRemove = -1;
                    AnimateButtonStates();
                    Invalidate();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                foreach (var bmp in recentThumbs.Values) { try { bmp?.Dispose(); } catch { } }
                recentThumbs.Clear();
                fTitle?.Dispose(); fSub?.Dispose(); fBtn?.Dispose(); fKey?.Dispose();
                fSecHead?.Dispose(); fCardTitle?.Dispose(); fCardMeta?.Dispose(); fClose?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
