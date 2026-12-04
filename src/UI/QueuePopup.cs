using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Floating Dark/OLED "Up next" queue popup: shows folder siblings + queued videos with 16:9 thumbnails,
    // episode badges, durations, click-to-play, remove, and Auto-play next toggle.
    sealed class QueuePopup : Form, IBlendPopup
    {
        float s;
        readonly UpNextQueue queue;
        readonly Func<bool> getAutoPlay;
        readonly Action toggleAutoPlay;
        readonly SmoothScroller sc;
        readonly Timer fade = new Timer { Interval = 15 };
        Font fTitle, fBody, fSmall, fBadge, fIcon;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

        Control ownerCtrl;
        string triggerId, hover;
        Rectangle anchor;
        bool closing, allowDeactivateClose = true, subMenuOpen;

        public event Action<string> PlayVideo, RemoveVideo, MarkUnwatched;

        public QueuePopup(float scale, UpNextQueue queue, Func<bool> getAutoPlay, Action toggleAutoPlay)
        {
            s = scale;
            this.queue = queue;
            this.getAutoPlay = getAutoPlay;
            this.toggleAutoPlay = toggleAutoPlay;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            BuildFonts();

            sc = new SmoothScroller(this, () => ContentH - ListRect().Height) { S = v => S(v) };
            fade.Tick += (o, e) => { double n = Opacity + 0.16; if (n >= 1) { n = 1; fade.Stop(); } Opacity = n; };
            ResizeForItems();
        }

        void BuildFonts()
        {
            var oTitle = fTitle; var oBody = fBody; var oSmall = fSmall; var oBadge = fBadge; var oIcon = fIcon;
            fTitle = Theme.UiSemi(10.5f, s);
            fBody = Theme.Ui(9.25f, s);
            fSmall = Theme.Ui(8.25f, s);
            fBadge = Theme.UiSemi(7.75f, s);
            fIcon = Theme.Icons(9f, s);
            oTitle?.Dispose(); oBody?.Dispose(); oSmall?.Dispose(); oBadge?.Dispose(); oIcon?.Dispose();
        }

        public float ScaleForTest => s;

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            ResizeForItems();
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        int PopupWidth => S(408);
        int HeaderH => S(44);
        int RowH => S(60);
        int ContentH => Math.Max(1, queue.Items.Count) * RowH;
        Rectangle ListRect() => new Rectangle(S(8), HeaderH + S(4), Width - S(16), Math.Max(RowH, Height - HeaderH - S(10)));

        public Control OwnerCtrl => ownerCtrl;
        public string TriggerId => triggerId;
        public bool IsClosingOrDisposed => closing || IsDisposed;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { BuildHits(); return hits; } }
        public void DisableAutoCloseForTest() => allowDeactivateClose = false;
        public void Wheel(int delta) => sc.Wheel(delta, S(64));

        public void ResizeForItems()
        {
            int visible = Math.Max(1, Math.Min(6, queue.Items.Count));
            ClientSize = new Size(PopupWidth, HeaderH + visible * RowH + S(12));
            sc.Fit();
            if (!anchor.IsEmpty) Place();
        }

        public void ScrollToCurrent()
        {
            int idx = queue.Items.FindIndex(x => x.IsCurrent);
            var lr = ListRect();
            if (idx >= 0 && ContentH > lr.Height)
                sc.JumpTo(idx * RowH - (lr.Height - RowH) / 2);
        }

        public void RefreshView()
        {
            if (IsDisposed || closing) return;
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
        }

        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = "queue")
        {
            PopupMenu.RegisterOpen(this);
            ownerCtrl = owner;
            triggerId = trigger;
            anchor = owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient;
            SetScale(Dpi.ForRect(anchor));
            ResizeForItems();
            ScrollToCurrent();
            Place();
            var form = owner?.FindForm();
            if (form != null) Owner = form is OverlayWindow ? form.Owner : form;
            Opacity = 0;
            Show();
            Activate();
            Focus();
            fade.Start();
        }

        void Place()
        {
            if (anchor.IsEmpty) return;
            var wa = Screen.FromRectangle(anchor).WorkingArea;
            int gap = S(6);
            int x = Math.Max(wa.Left + gap, Math.Min(anchor.Right - Width, wa.Right - Width - gap));
            int y = anchor.Top - gap - Height;
            if (y < wa.Top + gap) y = Math.Min(wa.Bottom - Height - gap, anchor.Bottom + gap);
            Location = new Point(x, y);
        }

        public void ClosePopup()
        {
            if (closing || IsDisposed) return;
            closing = true;
            PopupMenu.NotifyClosed(this, ownerCtrl, triggerId);
            fade.Stop();
            Close();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (allowDeactivateClose && !subMenuOpen && !closing && IsHandleCreated) BeginInvoke((Action)ClosePopup);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { ClosePopup(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void BuildHits()
        {
            hits.Clear();
            hits["autoplay"] = new Rectangle(Width - S(150), S(8), S(138), S(28));
            var lr = ListRect();
            int barPad = ContentH > lr.Height ? S(10) : 0;
            int y = lr.Y - sc.Value;
            for (int i = 0; i < queue.Items.Count; i++)
            {
                var row = new Rectangle(lr.X, y, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y - RowH && row.Top <= lr.Bottom + RowH)
                {
                    var del = new Rectangle(row.Right - S(30), row.Y + (row.Height - S(24)) / 2, S(24), S(24));
                    hits["del:" + i] = del;
                    hits["play:" + i] = new Rectangle(row.X, row.Y, del.Left - S(4) - row.X, row.Height);
                }
                y += RowH;
            }
        }

        string HitAt(Point p)
        {
            BuildHits();
            if (hits.TryGetValue("autoplay", out var ar) && ar.Contains(p)) return "autoplay";
            var lr = ListRect();
            if (!lr.Contains(p)) return null;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("del:") && kv.Value.Contains(p)) return kv.Key;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("play:") && kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        public void MarkUnwatchedForTest(int index)
        {
            if (index < 0 || index >= queue.Items.Count) return;
            var it = queue.Items[index];
            if (!it.Watched) return;
            it.Watched = false;
            MarkUnwatched?.Invoke(it.Path);
            Invalidate();
        }

        void ShowWatchedMenu(int index, Point clientLoc)
        {
            if (index < 0 || index >= queue.Items.Count) return;
            var it = queue.Items[index];
            if (!it.Watched) return;
            string path = it.Path;
            var items = new List<PopupItem>
            {
                new PopupItem
                {
                    Text = "Mark as unwatched",
                    Click = () =>
                    {
                        it.Watched = false;
                        MarkUnwatched?.Invoke(path);
                        Invalidate();
                    },
                },
            };
            subMenuOpen = true;
            var menu = new PopupMenu(s, items, 4, S(180)) { SubPopup = true };
            menu.FormClosed += (o, e) =>
            {
                subMenuOpen = false;
                if (!closing && !IsDisposed) { Activate(); Focus(); Invalidate(); }
            };
            menu.OpenAt(this, new Rectangle(clientLoc, new Size(1, 1)), "queue-ctx");
        }

        public void Press(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (key == "autoplay") { toggleAutoPlay?.Invoke(); Invalidate(); return; }
            if (key.StartsWith("del:") && int.TryParse(key.Substring(4), out int di) && di >= 0 && di < queue.Items.Count)
            {
                string p = queue.Items[di].Path;
                RemoveVideo?.Invoke(p);
                ResizeForItems();
                Invalidate();
                return;
            }
            if (key.StartsWith("play:") && int.TryParse(key.Substring(5), out int pi) && pi >= 0 && pi < queue.Items.Count)
            {
                string p = queue.Items[pi].Path;
                ClosePopup();
                PlayVideo?.Invoke(p);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            BuildHits();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.Fill(g, surface, Theme.MenuBack, S(10));

            // Header
            TextRenderer.DrawText(g, "Up next", fTitle, new Rectangle(S(14), S(10), S(82), S(24)), Theme.Text, Ux.L);
            string countText = queue.Items.Count + (queue.Items.Count == 1 ? " video" : " videos");
            TextRenderer.DrawText(g, countText, fSmall, new Rectangle(S(88), S(10), S(110), S(24)), Theme.Dim, Ux.L);

            var ar = hits["autoplay"];
            bool autoOn = getAutoPlay?.Invoke() ?? true;
            if (hover == "autoplay") Theme.Fill(g, ar, Theme.CardHi, S(7));
            TextRenderer.DrawText(g, "Auto-play", fSmall, new Rectangle(ar.X + S(6), ar.Y, ar.Width - S(48), ar.Height), Theme.Sub, Ux.R);
            var pill = new RectangleF(ar.Right - S(40), ar.Y + S(5), S(34), S(18));
            if (autoOn) Theme.Fill(g, pill, Theme.Accent, pill.Height / 2);
            else Theme.Stroke(g, pill, Theme.Sub, pill.Height / 2, Math.Max(1, s));
            float d = autoOn ? S(12) : S(10);
            float kx = autoOn ? pill.Right - S(3) - d : pill.X + S(4);
            using (var b = new SolidBrush(autoOn ? Theme.Ink : Theme.Sub)) g.FillEllipse(b, kx, pill.Y + (pill.Height - d) / 2, d, d);

            using (var sep = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border))
                g.DrawLine(sep, S(10), HeaderH, Width - S(10), HeaderH);

            var lr = ListRect();
            if (queue.Items.Count == 0)
            {
                TextRenderer.DrawText(g, "No upcoming videos.", fBody, lr, Theme.Dim, Ux.C);
                Theme.Stroke(g, surface, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));
                return;
            }

            g.SetClip(lr);
            int barPad = ContentH > lr.Height ? S(10) : 0;
            int y = lr.Y - sc.Value;
            for (int i = 0; i < queue.Items.Count; i++)
            {
                var it = queue.Items[i];
                var row = new Rectangle(lr.X, y, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y && row.Top <= lr.Bottom)
                {
                    bool hot = hover == "play:" + i || hover == "del:" + i;
                    Theme.Fill(g, row, it.IsCurrent ? Theme.MenuHi : hot ? Theme.CardHi : Theme.CardSoft, S(7));
                    if (it.IsCurrent)
                    {
                        Theme.Fill(g, new RectangleF(row.X + S(3), row.Y + S(10), S(3), row.Height - S(20)), Theme.Accent, S(1.5f));
                        Theme.Stroke(g, row, Theme.Accent, S(7), Math.Max(1, s));
                    }

                    // 16:9 thumbnail box
                    var thumbR = new Rectangle(row.X + S(10), row.Y + (row.Height - S(45)) / 2, S(80), S(45));
                    using (var clipPath = Theme.Round(thumbR, S(5)))
                    {
                        if (it.Thumbnail != null)
                        {
                            var prevClip = g.Clip;
                            g.SetClip(clipPath, CombineMode.Intersect);
                            var prevInterp = g.InterpolationMode;
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(it.Thumbnail, thumbR);
                            if (it.Watched && !it.IsCurrent)
                                using (var dim = new SolidBrush(Color.FromArgb(80, 0, 0, 0))) g.FillRectangle(dim, thumbR);
                            g.InterpolationMode = prevInterp;
                            g.Clip = prevClip;
                        }
                        else
                        {
                            Theme.Fill(g, thumbR, Theme.Card, S(5));
                            Theme.Glyph(g, Theme.GPlay, fIcon, thumbR, it.IsCurrent ? Theme.Accent : Theme.Dim);
                        }
                    }
                    Theme.Stroke(g, thumbR, Theme.Border, S(5), Math.Max(1, s));

                    int tx = thumbR.Right + S(10), rightLimit = hits["del:" + i].Left - S(4);
                    if (it.Watched)
                    {
                        float cx = rightLimit - S(10), cy = row.Y + row.Height / 2f;
                        using (var pen = new Pen(Theme.Accent, Math.Max(1.6f, s * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(pen, new[] { new PointF(cx - S(4.0f), cy + S(0.4f)), new PointF(cx - S(1.1f), cy + S(3.2f)), new PointF(cx + S(4.2f), cy - S(2.8f)) });
                        rightLimit -= S(22);
                    }
                    int badgeW = 0;
                    if (!string.IsNullOrEmpty(it.Badge))
                    {
                        badgeW = TextRenderer.MeasureText(it.Badge, fBadge, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + S(12);
                        var br = new Rectangle(tx, row.Y + S(10), badgeW, S(18));
                        Theme.Fill(g, br, Theme.AccentSoft, S(4));
                        TextRenderer.DrawText(g, it.Badge, fBadge, br, it.Watched && !it.IsCurrent ? Theme.Sub : Theme.Accent, Ux.C);
                        tx += badgeW + S(6);
                    }
                    TextRenderer.DrawText(g, it.Title, fBody, new Rectangle(tx, row.Y + S(8), Math.Max(S(40), rightLimit - tx), S(22)),
                        it.IsCurrent ? Theme.Accent : it.Watched ? Theme.Sub : Theme.Text, Ux.L);

                    string sub = it.IsCurrent ? "Playing now" : "";
                    if (it.Duration > 0) sub = sub.Length > 0 ? sub + " · " + BottomBar.Time(it.Duration) : BottomBar.Time(it.Duration);
                    if (sub.Length > 0)
                        TextRenderer.DrawText(g, sub, fSmall, new Rectangle(thumbR.Right + S(10), row.Y + S(31), rightLimit - (thumbR.Right + S(10)), S(18)), Theme.Dim, Ux.L);

                    var dr = hits["del:" + i];
                    bool dHot = hover == "del:" + i;
                    if (dHot) Theme.Fill(g, dr, Color.FromArgb(60, Theme.Red), S(5));
                    TextRenderer.DrawText(g, "×", fBody, dr, dHot ? Theme.Red : Theme.Dim, Ux.C);
                }
                y += RowH;
            }
            sc.DrawBar(g);
            g.ResetClip();

            Theme.Stroke(g, surface, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(64)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); sc.MouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            string h = HitAt(e.Location);
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sc.MouseUp(e)) return;
            string h = HitAt(e.Location);
            if (e.Button == MouseButtons.Right && h != null && (h.StartsWith("play:") || h.StartsWith("del:")))
            {
                if (int.TryParse(h.Substring(h.IndexOf(':') + 1), out int ri)) ShowWatchedMenu(ri, e.Location);
                return;
            }
            if (e.Button == MouseButtons.Left && h != null) Press(h);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != null) { hover = null; Invalidate(); } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fade.Dispose(); sc.Dispose(); fTitle.Dispose(); fBody.Dispose(); fSmall.Dispose(); fBadge.Dispose(); fIcon.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
