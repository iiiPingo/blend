using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Cinematic top header floating over the video's top edge scrim:
    // elevated Blend emblem, crisp shadowed file title, stream download pill, frosted-glass action pills,
    // and rounded window controls. Preserves empty-space drag, double-click maximize, top resize, and system menu.
    sealed class TopBar : Control, ILayeredOverlayContent
    {
        float s;
        Font fTitle, fIcon, fChrome, fPill;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly Dictionary<string, float> btnHoverT = new Dictionary<string, float>();
        readonly Dictionary<string, float> btnPressT = new Dictionary<string, float>();
        readonly HintWindow hint;
        string hover, pressed;
        bool captionDown;
        Point captionOrigin;
        Rectangle downloadPillRect;

        public bool IsLayeredHosted { get; set; }
        public float DpiScale => s;
        public float CornerRadiusPx => 0f;

        public event Action LayeredInvalidated;

        public string Title;                        // null = no video
        public bool Pinned, Mini, Maximized, Fullscreen, StopAfterCurrent;
        public bool ShowEdit = true;                // the film button beside Settings
        public StreamDownloadStatus DownloadStatus = StreamDownloadStatus.Idle;
        public double DownloadPercent;
        public double DownloadBytesPerSec;
        public string DownloadSavedPath;
        public string DownloadActiveTitle;
        public double DownloadEtaSeconds = -1;
        public int DownloadActiveCount;
        public string DownloadBatchText;     // a season-pack download: "3/12 · 42%", shown in place of the percent and speed
        string DownloadPillText => DownloadBatchText ?? StreamDownloader.FormatPillText(DownloadPercent, DownloadBytesPerSec);

        public event Action PinToggle, CastScreen, EditVideo, OpenSettings, Minimize, MaximizeToggle, CloseWindow;
        public event Action DownloadCancel, DownloadOpenFolder, DownloadOpenTab;
        public event Action<Rectangle> PinMenu;
        public event Action<int> SizeMove;          // a WM_NCHITTEST code: caption drag or a top resize edge
        public event Action<Point> SystemMenu;      // right-click on empty space: screen coords
        public event Action<string> Pressed;        // any press (closes an open popup)

        public TopBar(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = S(BarHeight);
            BuildFonts();
            hint = new HintWindow(scale);
        }

        protected override void OnInvalidated(InvalidateEventArgs e)
        {
            base.OnInvalidated(e);
            LayeredInvalidated?.Invoke();
        }

        void BuildFonts()
        {
            fTitle?.Dispose(); fIcon?.Dispose(); fChrome?.Dispose(); fPill?.Dispose();
            fTitle = Theme.UiSemi(9.75f, s);
            fIcon = Theme.Icons(12f, s);
            fChrome = Theme.Icons(7.5f, s);
            fPill = Theme.UiSemi(8.25f, s);
        }

        public void SetDownloadState(StreamDownloadStatus status, double percent, double bytesPerSec, string savedPath = null,
            string activeTitle = null, double etaSeconds = -1, int activeCount = 1, string batchText = null)
        {
            DownloadStatus = status;
            DownloadBatchText = status == StreamDownloadStatus.Downloading ? batchText : null;
            DownloadPercent = Math.Max(0, Math.Min(100, percent));
            DownloadBytesPerSec = Math.Max(0, bytesPerSec);
            DownloadSavedPath = savedPath;
            DownloadActiveTitle = activeTitle;
            DownloadEtaSeconds = etaSeconds;
            DownloadActiveCount = status == StreamDownloadStatus.Downloading ? Math.Max(1, activeCount) : 0;
            Invalidate();
        }

        public void ClearDownloadState()
        {
            if (DownloadStatus == StreamDownloadStatus.Idle && DownloadSavedPath == null && DownloadActiveTitle == null) return;
            DownloadStatus = StreamDownloadStatus.Idle;
            DownloadPercent = 0;
            DownloadBytesPerSec = 0;
            DownloadSavedPath = null;
            DownloadActiveTitle = null;
            DownloadEtaSeconds = -1;
            DownloadActiveCount = 0;
            DownloadBatchText = null;
            if (hover == "dl:cancel" || hover == "dl:open" || hover == "dl:pill") { SetHoverKey(null); hint.Cancel(); }
            if (pressed == "dl:cancel" || pressed == "dl:open" || pressed == "dl:pill") pressed = null;
            Invalidate();
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            Height = S(BarHeight);
            BuildFonts();
            hint.SetScale(scale);
            Invalidate();
        }

        public const int BarHeight = 44;
        int S(float v) => (int)Math.Round(v * s);

        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }

        void DoLayout()
        {
            hits.Clear();
            downloadPillRect = Rectangle.Empty;
            int w = S(46), r = Width;
            r -= w; hits["close"] = new Rectangle(r, 0, w, Height);
            if (!Mini) { r -= w; hits["max"] = new Rectangle(r, 0, w, Height); }
            r -= w; hits["min"] = new Rectangle(r, 0, w, Height);
            int b = S(36), y = (Height - b) / 2;
            r -= S(8) + b; hits["settings"] = new Rectangle(r, y, b, b);
            if (ShowEdit) { r -= S(2) + b; hits["edit"] = new Rectangle(r, y, b, b); }
            r -= S(2) + b; hits["cast"] = new Rectangle(r, y, b, b);
            r -= S(2) + b; hits["pin"] = new Rectangle(r, y, b, b);

            int pillRightLimit = hits["pin"].X - S(8);
            int minTitleRight = S(44) + S(44);
            int availW = pillRightLimit - minTitleRight;
            int pillH = S(25);
            int pillY = (Height - pillH) / 2;
            const TextFormatFlags MeasureFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

            if (DownloadStatus == StreamDownloadStatus.Downloading && availW >= S(84))
            {
                string txt = DownloadPillText;
                int textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                int iconW = S(12), cancelSz = S(18);
                int pillW = S(9) + iconW + S(6) + textW + S(5) + cancelSz + S(4);
                if (pillW > availW)
                {
                    txt = ((int)Math.Round(Math.Max(0, Math.Min(100, DownloadPercent)))).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                    textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                    pillW = S(9) + iconW + S(6) + textW + S(5) + cancelSz + S(4);
                }
                if (pillW <= availW)
                {
                    downloadPillRect = new Rectangle(pillRightLimit - pillW, pillY, pillW, pillH);
                    var cancelR = new Rectangle(downloadPillRect.Right - S(4) - cancelSz, pillY + (pillH - cancelSz) / 2, cancelSz, cancelSz);
                    hits["dl:cancel"] = cancelR;
                    hits["dl:pill"] = new Rectangle(downloadPillRect.X, downloadPillRect.Y, Math.Max(1, cancelR.X - downloadPillRect.X), downloadPillRect.Height);
                }
            }
            else if (DownloadStatus == StreamDownloadStatus.Completed && availW >= S(84))
            {
                string txt = "Saved · Open";
                int textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                int iconW = S(12);
                int pillW = S(10) + iconW + S(6) + textW + S(10);
                if (pillW <= availW)
                {
                    downloadPillRect = new Rectangle(pillRightLimit - pillW, pillY, pillW, pillH);
                    hits["dl:open"] = downloadPillRect;
                }
            }
        }

        public Rectangle DownloadPillRect { get { DoLayout(); return downloadPillRect; } }

        public Rectangle TitleRect
        {
            get
            {
                DoLayout();
                int x = S(46);
                int rightBound = !downloadPillRect.IsEmpty ? downloadPillRect.X - S(8) : hits["pin"].X - S(8);
                return new Rectangle(x, 0, Math.Max(0, rightBound - x), Height);
            }
        }

        float HoverVal(string key) => btnHoverT.TryGetValue(key, out float v) ? Motion.Clamp01(v) : (hover == key ? 1f : 0f);
        float PressVal(string key) => btnPressT.TryGetValue(key, out float v) ? Motion.Clamp01(v) : (pressed == key ? 1f : 0f);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);
            Surface.DrawCinematicScrim(g, new Rectangle(0, 0, Width, Height), fromTop: true, maxAlpha: 170);
            PaintLayered(g, floating: false);
        }

        public void PaintLayered(Graphics g, bool floating)
        {
            DoLayout();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (floating)
            {
                // Alpha=1 hit canvas keeps empty-space window drag, double-click maximize, top-edge resize,
                // and right-click system menu active on UpdateLayeredWindow while visually 100% transparent
                // over OverlayWindow's smooth 88px top cinematic edge scrim.
                g.FillRectangle(Theme.Brush(Color.FromArgb(1, 0, 0, 0)), 0, 0, Width, Height);
            }

            if (DownloadStatus == StreamDownloadStatus.Downloading && Width > 0)
            {
                int stripH = Math.Max(2, S(2));
                var prevSmooth = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.None;
                g.FillRectangle(Theme.Brush(Color.FromArgb(42, Theme.Accent)), 0, 0, Width, stripH);
                double frac = Math.Max(0, Math.Min(100, DownloadPercent)) / 100.0;
                int fillW = frac > 0 ? Math.Max(Math.Max(2, S(3)), (int)Math.Round(Width * frac)) : 0;
                if (fillW > 0)
                    g.FillRectangle(Theme.Brush(Theme.Accent), 0, 0, Math.Min(Width, fillW), stripH);
                g.SmoothingMode = prevSmooth;
            }

            int logo = S(23);
            var logoRect = new RectangleF(S(13), (Height - logo) / 2f, logo, logo);
            Surface.DrawFeatheredShadow(g, logoRect, logo * 0.24f, S(5), S(1.5f), 0.7f);
            Logo.Draw(g, logoRect);

            var tr = TitleRect;
            if (StopAfterCurrent && tr.Width > S(110))
            {
                using (var fPillStop = Theme.UiSemi(8f, s))
                {
                    string pillText = "Stop after";
                    int pw = TextRenderer.MeasureText(pillText, fPillStop, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(18);
                    var pill = new RectangleF(tr.Right - pw, (Height - S(22)) / 2f, pw, S(22));
                    Surface.DrawSmokedGlass(g, pill, pill.Height / 2f, 208, s);
                    Theme.Stroke(g, new RectangleF(pill.X + 0.5f, pill.Y + 0.5f, pill.Width - 1f, pill.Height - 1f), Color.FromArgb(130, Theme.Accent), pill.Height / 2f, 1f);
                    Surface.DrawText(g, pillText, fPillStop, pill, Theme.Accent, Ux.C);
                    tr = new Rectangle(tr.X, tr.Y, Math.Max(0, tr.Width - pw - S(8)), tr.Height);
                }
            }

            Color titleCol = Title == null ? Color.FromArgb(215, Theme.Sub) : Theme.Text;
            string shownTitle = Title ?? "Blend";
            if (Bidi.HasRtl(shownTitle)) MixedText.Draw(g, shownTitle, fTitle, Rectangle.Round(tr), titleCol);
            else Surface.DrawText(g, shownTitle, fTitle, tr, titleCol, Ux.L, shadowAlpha: 165);

            if (!downloadPillRect.IsEmpty)
                DrawDownloadPill(g, downloadPillRect);

            // Right-side frosted-glass action pills (Pin, Cast, Edit, Settings)
            DrawActionPill(g, "pin", Pinned, true, box =>
            {
                float ib = S(16);
                Color ic = Pinned ? Theme.Ink : Motion.Lerp(Color.FromArgb(225, 228, 234), Color.White, HoverVal("pin"));
                Theme.DrawOnTopIcon(g, new RectangleF(box.X + (box.Width - ib) / 2f, box.Y + (box.Height - ib) / 2f, ib, ib), ic, s);
            });

            DrawActionPill(g, "cast", false, true, box =>
            {
                Color ic = Motion.Lerp(Color.FromArgb(228, 230, 236), Color.White, HoverVal("cast"));
                DrawCastIcon(g, Rectangle.Round(box), ic);
            });

            if (hits.ContainsKey("edit"))
            {
                bool can = Title != null;
                DrawActionPill(g, "edit", false, can, box =>
                {
                    Color ic = can ? Motion.Lerp(Color.FromArgb(228, 230, 236), Color.White, HoverVal("edit")) : Color.FromArgb(135, Theme.Dim);
                    DrawFilmIcon(g, Rectangle.Round(box), ic);
                });
            }

            DrawActionPill(g, "settings", false, true, box =>
            {
                Color ic = Motion.Lerp(Color.FromArgb(225, 228, 234), Color.White, HoverVal("settings"));
                Surface.DrawGlyph(g, Theme.GSettings, fIcon, box, ic, shadowAlpha: 110);
            });

            Chrome(g, "min", Theme.GMinimize);
            if (hits.ContainsKey("max")) Chrome(g, "max", Fullscreen ? Theme.GExitFull : Maximized ? Theme.GRestore : Theme.GMaximize);
            Chrome(g, "close", Theme.GClose);
        }

        void DrawActionPill(Graphics g, string key, bool activeAccent, bool enabled, Action<RectangleF> drawIcon)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            float hT = enabled ? HoverVal(key) : 0f;
            float pT = enabled ? PressVal(key) : 0f;
            float settle = pT * 0.9f * s;
            var box = new RectangleF(r.X + S(3), r.Y + S(3) + settle, r.Width - S(6), r.Height - S(6));
            float rad = S(9f);

            if (activeAccent)
            {
                Surface.DrawPrimaryAccent(g, box, rad, hT, pT, s, specularRim: true);
            }
            else if (enabled && (hT > 0.01f || pT > 0.01f))
            {
                byte a = (byte)Math.Round(Motion.Lerp(0f, 192f, hT) + 28f * pT);
                Surface.DrawFrostedPill(g, box, rad, hT, pT, s, baseAlpha: a);
            }
            drawIcon(box);
        }

        void DrawDownloadPill(Graphics g, Rectangle pill)
        {
            float rad = pill.Height / 2f;
            var pf = new RectangleF(pill.X, pill.Y, pill.Width, pill.Height);

            if (DownloadStatus == StreamDownloadStatus.Downloading)
            {
                float pillHover = HoverVal("dl:pill"), pillPress = PressVal("dl:pill");
                Surface.DrawSmokedGlass(g, pf, rad, (byte)Math.Round(Motion.Lerp(224f, 240f, pillHover)), s);
                if (pillHover > 0.01f || pillPress > 0.01f)
                    Theme.Fill(g, pf, Color.FromArgb((int)Math.Round(24 * pillHover + 18 * pillPress), 255, 255, 255), rad);

                // Slim accent progress bar along the bottom edge of the frosted pill
                var clipState = g.Save();
                using (var clipPath = Theme.Round(pf, rad))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    int barH = Math.Max(2, S(2.5f));
                    float barY = pf.Bottom - barH;
                    g.FillRectangle(Theme.Brush(Color.FromArgb(46, Theme.Accent)), pf.X, barY, pf.Width, barH);
                    double frac = Math.Max(0, Math.Min(100, DownloadPercent)) / 100.0;
                    if (frac > 0.005)
                    {
                        float fillW = Math.Max(barH, (float)(pf.Width * frac));
                        g.FillRectangle(Theme.Brush(Theme.Accent), pf.X, barY, Math.Min(pf.Width, fillW), barH);
                    }
                }
                g.Restore(clipState);

                int iconSz = S(12);
                var iconBox = new Rectangle(pill.X + S(9), pill.Y + (pill.Height - iconSz) / 2, iconSz, iconSz);
                DrawTinyDownloadIcon(g, iconBox, Theme.Accent);

                Rectangle cancelRect = hits.TryGetValue("dl:cancel", out var cr) ? cr : Rectangle.Empty;
                int textX = iconBox.Right + S(6);
                int textW = Math.Max(0, (cancelRect.IsEmpty ? pill.Right - S(8) : cancelRect.X - S(4)) - textX);
                string fullTxt = DownloadPillText;
                int fullW = TextRenderer.MeasureText(fullTxt, fPill, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                string shownTxt = fullW <= textW + S(2)
                    ? fullTxt
                    : ((int)Math.Round(Math.Max(0, Math.Min(100, DownloadPercent)))).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                Surface.DrawText(g, shownTxt, fPill, new RectangleF(textX, pill.Y, textW, pill.Height), Theme.Text, Ux.L);

                if (!cancelRect.IsEmpty)
                {
                    float hT = HoverVal("dl:cancel"), pT = PressVal("dl:cancel");
                    if (hT > 0.01f || pT > 0.01f)
                        Theme.Fill(g, cancelRect, Color.FromArgb((int)Math.Round(56 * Math.Max(hT, pT)), 255, 255, 255), cancelRect.Height / 2f);
                    float cx = cancelRect.X + cancelRect.Width / 2f, cy = cancelRect.Y + cancelRect.Height / 2f, d = 3.1f * s;
                    var stState = g.Save();
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var pen = new Pen(Motion.Lerp(Theme.Sub, Theme.Text, hT), Math.Max(1.2f, 1.35f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                        g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                    }
                    g.Restore(stState);
                }
            }
            else if (DownloadStatus == StreamDownloadStatus.Completed)
            {
                float hT = HoverVal("dl:open"), pT = PressVal("dl:open");
                Surface.DrawSmokedGlass(g, pf, rad, 218, s);
                Theme.Fill(g, pf, Color.FromArgb((int)Math.Round(Motion.Lerp(38, 68, hT) + 18 * pT), Theme.Accent), rad);
                Theme.Stroke(g, new RectangleF(pf.X + 0.5f, pf.Y + 0.5f, pf.Width - 1f, pf.Height - 1f), Color.FromArgb(185, Theme.Accent), rad, Math.Max(1f, s));

                int iconSz = S(12);
                var iconBox = new Rectangle(pill.X + S(10), pill.Y + (pill.Height - iconSz) / 2, iconSz, iconSz);
                DrawTinyFolderCheckIcon(g, iconBox, Theme.Accent);

                int textX = iconBox.Right + S(6);
                int textW = Math.Max(0, pill.Right - S(8) - textX);
                Surface.DrawText(g, "Saved · Open", fPill, new RectangleF(textX, pill.Y, textW, pill.Height), Theme.Accent, Ux.L);
            }
        }

        void DrawTinyDownloadIcon(Graphics g, Rectangle box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, Math.Max(1.2f, 1.3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, cx, cy - 4.4f * s, cx, cy + 1.5f * s);
                g.DrawLine(pen, cx - 2.6f * s, cy - 0.9f * s, cx, cy + 1.7f * s);
                g.DrawLine(pen, cx + 2.6f * s, cy - 0.9f * s, cx, cy + 1.7f * s);
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 4.6f * s, cy + 1.8f * s),
                    new PointF(cx - 4.6f * s, cy + 4.3f * s),
                    new PointF(cx + 4.6f * s, cy + 4.3f * s),
                    new PointF(cx + 4.6f * s, cy + 1.8f * s),
                });
            }
            g.Restore(state);
        }

        void DrawTinyFolderCheckIcon(Graphics g, Rectangle box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = cx - 5.2f * s, r = cx + 5.2f * s, t = cy - 4.2f * s, b = cy + 4.2f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, Math.Max(1.2f, 1.3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(l, b),
                    new PointF(l, t),
                    new PointF(l + 3.8f * s, t),
                    new PointF(l + 5.0f * s, t + 1.6f * s),
                    new PointF(r, t + 1.6f * s),
                    new PointF(r, b),
                    new PointF(l, b),
                });
            }
            g.Restore(state);
        }

        void DrawCastIcon(Graphics g, Rectangle box, Color c)
        {
            float w = 1.3f * s;
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = cx - 7.5f * s, r = cx + 7.5f * s, t = cy - 6.0f * s, b = cy + 6.0f * s;
            float d = 4.0f * s;
            float ox = l + 0.5f * s, oy = b - 0.5f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var path = new GraphicsPath())
            {
                path.AddLine(l, cy - 2.0f * s, l, t + d / 2f);
                path.AddArc(l, t, d, d, 180, 90);
                path.AddArc(r - d, t, d, d, 270, 90);
                path.AddArc(r - d, b - d, d, d, 0, 90);
                path.AddLine(r - d / 2f, b, ox + 8.0f * s, b);
                g.DrawPath(pen, path);

                float r1 = 3.2f * s, r2 = 6.0f * s;
                g.DrawArc(pen, ox - r1, oy - r1, r1 * 2f, r1 * 2f, 270, 90);
                g.DrawArc(pen, ox - r2, oy - r2, r2 * 2f, r2 * 2f, 270, 90);
            }
            float dotR = 1.0f * s;
            g.FillEllipse(Theme.Brush(c), ox - dotR, oy - dotR, dotR * 2f, dotR * 2f);
            g.Restore(state);
        }

        void DrawFilmIcon(Graphics g, Rectangle box, Color c)
        {
            float w = 1.3f * s;
            float Snap(float v) => (int)Math.Round(w) % 2 == 1 ? (float)Math.Floor(v) + 0.5f : (float)Math.Round(v);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = Snap(cx - 7.5f * s), r = Snap(cx + 7.5f * s), t = Snap(cy - 7f * s), b = Snap(cy + 7f * s);
            float a = Snap(l + 3.8f * s), z = Snap(r - 3.8f * s), mid = Snap(cy), d = 5f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                using (var path = new GraphicsPath())
                {
                    path.AddArc(l, t, d, d, 180, 90);
                    path.AddArc(r - d, t, d, d, 270, 90);
                    path.AddArc(r - d, b - d, d, d, 0, 90);
                    path.AddArc(l, b - d, d, d, 90, 90);
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                g.DrawLine(pen, a, t, a, b);
                g.DrawLine(pen, z, t, z, b);
                g.DrawLine(pen, l, mid, r, mid);
                foreach (float y in new[] { Snap((t + mid) / 2f), Snap((mid + b) / 2f) })
                {
                    g.DrawLine(pen, l, y, a, y);
                    g.DrawLine(pen, z, y, r, y);
                }
            }
            g.Restore(state);
        }

        void Chrome(Graphics g, string key, string glyph)
        {
            var r = hits[key];
            float hT = HoverVal(key), pT = PressVal(key);
            if (hT > 0.01f || pT > 0.01f)
            {
                var pill = new RectangleF(r.X + S(4), r.Y + S(5), r.Width - S(8), r.Height - S(10));
                float rad = S(8f);
                if (key == "close")
                {
                    int a = (int)Math.Round(Motion.Lerp(0f, 232f, hT));
                    Color cTop = Color.FromArgb(a, Theme.Mix(Theme.CloseRed, Color.White, 0.12f));
                    Color cBot = Color.FromArgb(a, Theme.Mix(Theme.CloseRed, Color.Black, pT > 0.1f ? 0.18f : 0.06f));
                    Theme.FillGradient(g, pill, cTop, cBot, rad);
                    Surface.DrawSpecularRim(g, pill, rad, Color.FromArgb((int)(54 * hT), 255, 255, 255), Color.FromArgb((int)(14 * hT), 0, 0, 0), 1f);
                }
                else
                {
                    byte a = (byte)Math.Round(Motion.Lerp(0f, 184f, hT) + 28f * pT);
                    Surface.DrawFrostedPill(g, pill, rad, hT, pT, s, baseAlpha: a);
                }
            }
            Color fg = key == "close" && hT > 0.25f
                ? Color.White
                : Motion.Lerp(Color.FromArgb(215, 218, 224), Color.White, hT);
            Surface.DrawGlyph(g, glyph, fChrome, r, fg, shadowAlpha: hT > 0.25f ? 0 : 120);
        }

        void SetHoverKey(string next)
        {
            if (hover == next) return;
            string prev = hover;
            hover = next;
            if (prev != null) AnimateBtnHover(prev, 0f);
            if (next != null) AnimateBtnHover(next, 1f);
        }

        void AnimateBtnHover(string key, float target)
        {
            float cur = btnHoverT.TryGetValue(key, out float v) ? v : 0f;
            Motion.To(this, "th:" + key, cur, target, Motion.HoverMs, val =>
            {
                btnHoverT[key] = val;
                Invalidate();
            }, Motion.EaseOutQuint, allowHidden: true);
        }

        void AnimateBtnPress(string key, float target)
        {
            if (key == null) return;
            float cur = btnPressT.TryGetValue(key, out float v) ? v : 0f;
            Motion.SpringTo(this, "tp:" + key, cur, target, val =>
            {
                btnPressT[key] = val;
                Invalidate();
            }, naturalFreq: target > 0.5f ? 46f : 38f, dampingRatio: 0.84f, allowHidden: true);
        }

        public string Tip(string key)
        {
            switch (key)
            {
                case "pin": return Pinned ? (Mini ? "Leave the mini-player" : "Stop keeping on top") : "Mini-player, stays on top (right-click for more)";
                case "dl:pill":
                {
                    int pct = (int)Math.Round(Math.Max(0, Math.Min(100, DownloadPercent)));
                    string spd = DownloadManager.FormatSpeedEta(DownloadBytesPerSec, DownloadEtaSeconds, false);
                    string stats = (DownloadBatchText != null ? "Episode " + DownloadBatchText : pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%") +
                        " · " + spd + " · Click to open Downloads";
                    return !string.IsNullOrWhiteSpace(DownloadActiveTitle)
                        ? DownloadActiveTitle + "\n" + stats
                        : stats;
                }
                case "dl:cancel": return "Cancel download (keeps playing)";
                case "dl:open": return "Show saved file in Explorer";
                case "cast": return "Cast screen (Win+K)";
                case "edit": return "Edit video";
                case "settings": return "Settings";
                case "min": return "Minimize";
                case "max": return Fullscreen ? "Leave fullscreen" : Maximized ? "Restore" : "Maximize";
                case "close": return "Close";
                default: return null;
            }
        }

        string HitAt(Point p)
        {
            DoLayout();
            foreach (var kv in hits) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        public int EdgeAt(Point p)
        {
            if (Maximized || Fullscreen || p.Y >= S(5)) return 0;
            return p.X < S(8) ? Native.HTTOPLEFT : p.X >= Width - S(8) ? Native.HTTOPRIGHT : Native.HTTOP;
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
                    if (!Fullscreen) SizeMove?.Invoke(Native.HTCAPTION);
                }
                return;
            }
            int edge = EdgeAt(e.Location);
            string h = edge != 0 ? null : HitAt(e.Location);
            Cursor = edge == Native.HTTOPLEFT ? Cursors.SizeNWSE : edge == Native.HTTOPRIGHT ? Cursors.SizeNESW : edge == Native.HTTOP ? Cursors.SizeNS : h != null ? Cursors.Hand : Cursors.Default;
            if (h != hover)
            {
                SetHoverKey(h);
                Invalidate();
                if (h != null) hint.Point(this, hits[h], Tip(h), false); else hint.Cancel();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hint.Cancel();
            if (hover != null) { SetHoverKey(null); Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            hint.Cancel();
            int edge = EdgeAt(e.Location);
            string h = edge != 0 ? null : HitAt(e.Location);
            Pressed?.Invoke(h);
            if (e.Button == MouseButtons.Right)
            {
                if (h == "pin") PinMenu?.Invoke(hits["pin"]);
                else if (h == null) SystemMenu?.Invoke(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (edge != 0) { if (!Fullscreen) SizeMove?.Invoke(edge); return; }
            if (h == null)
            {
                if (Fullscreen) return;
                if (e.Clicks >= 2) { if (!Mini) MaximizeToggle?.Invoke(); }
                else { captionDown = true; captionOrigin = e.Location; Capture = true; }
                return;
            }
            pressed = h;
            AnimateBtnPress(h, 1f);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (captionDown) { captionDown = false; Capture = false; return; }
            string was = pressed;
            pressed = null;
            AnimateBtnPress(was, 0f);
            Invalidate();
            if (e.Button != MouseButtons.Left || was == null || was != HitAt(e.Location)) return;
            switch (was)
            {
                case "pin": PinToggle?.Invoke(); break;
                case "dl:pill": DownloadOpenTab?.Invoke(); break;
                case "dl:cancel": DownloadCancel?.Invoke(); break;
                case "dl:open": DownloadOpenFolder?.Invoke(); break;
                case "cast": CastScreen?.Invoke(); break;
                case "edit": EditVideo?.Invoke(); break;
                case "settings": OpenSettings?.Invoke(); break;
                case "min": Minimize?.Invoke(); break;
                case "max": MaximizeToggle?.Invoke(); break;
                case "close": CloseWindow?.Invoke(); break;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) captionDown = false;
        }

        public void Calm()
        {
            hint.Cancel();
            SetHoverKey(null);
            pressed = null;
            btnPressT.Clear();
            captionDown = false;
            Invalidate();
        }

        public void Press(string key)
        {
            if (!Hits.ContainsKey(key)) return;
            switch (key)
            {
                case "pin": PinToggle?.Invoke(); break;
                case "dl:pill": DownloadOpenTab?.Invoke(); break;
                case "dl:cancel": DownloadCancel?.Invoke(); break;
                case "dl:open": DownloadOpenFolder?.Invoke(); break;
                case "cast": CastScreen?.Invoke(); break;
                case "edit": EditVideo?.Invoke(); break;
                case "settings": OpenSettings?.Invoke(); break;
            }
        }

        public void HoverForTest(string key)
        {
            btnHoverT.Clear();
            btnPressT.Clear();
            hover = key;
            if (key != null) btnHoverT[key] = 1f;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                hint.Dispose();
                fTitle.Dispose(); fIcon.Dispose(); fChrome.Dispose(); fPill.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
