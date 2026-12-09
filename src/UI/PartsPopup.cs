using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // The editor's Parts list: a small popup hanging from the Parts button in the bar, only while it is wanted.
    // Pick a part (the video jumps to it), keep or cut it, move it earlier or later (buttons or drag), delete it.
    // Every change goes through the editor's undo history.
    sealed class PartsPopup : Form, IBlendPopup
    {
        float s;
        readonly EditTimeline timeline;
        readonly EditHistory history;
        readonly HintWindow hint;
        readonly SmoothScroller sc;
        Font fTitle, fBold, fBody, fSmall, fGlyph;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

        Control ownerCtrl;
        string triggerId, hover, pressed;
        Rectangle anchor;
        Point restLoc;
        bool opensAbove;
        const int SlidePx = 11;
        readonly PopupChrome chrome = new PopupChrome();
        float hoverRowY, hoverRowAlpha;
        bool closing, allowDeactivateClose = true;
        int dragPart = -1, dragStartY;
        bool dragMoved;

        public event Action TimelineChanged;
        public event Action<int> SelectPart;

        public PartsPopup(float scale, EditTimeline timeline, EditHistory history)
        {
            s = scale;
            this.timeline = timeline;
            this.history = history ?? new EditHistory(timeline);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            BuildFonts();
            hint = new HintWindow(scale);
            sc = new SmoothScroller(this, () => ListContentH - ListRect().Height) { S = v => S(v) };
            ResizeForContent();
        }

        void BuildFonts()
        {
            var oTitle = fTitle; var oBold = fBold; var oBody = fBody; var oSmall = fSmall; var oGlyph = fGlyph;
            fTitle = Theme.UiSemi(10.5f, s);
            fBold = Theme.UiSemi(9f, s);
            fBody = Theme.Ui(9f, s);
            fSmall = Theme.Ui(8.25f, s);
            fGlyph = Theme.Icons(8.5f, s);
            oTitle?.Dispose(); oBold?.Dispose(); oBody?.Dispose(); oSmall?.Dispose(); oGlyph?.Dispose();
        }

        public float ScaleForTest => s;

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            BuildFonts();
            hint.SetScale(s);
            ResizeForContent();
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        int PopupWidth => S(424);
        int HeaderH => S(38);
        int RowH => S(40);
        int ListContentH => Math.Max(1, timeline.Segments.Count) * RowH;
        Rectangle ListRect() => new Rectangle(S(8), HeaderH, Width - S(16), Math.Max(RowH, Height - HeaderH - S(8)));

        public Control OwnerCtrl => ownerCtrl;
        public string TriggerId => triggerId;
        public bool IsClosingOrDisposed => closing || IsDisposed;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { BuildHits(); return hits; } }
        public void DisableAutoCloseForTest() => allowDeactivateClose = false;
        public void Wheel(int delta) => sc.Wheel(delta, S(48));

        public void ResizeForContent()
        {
            int visibleRows = Math.Max(1, Math.Min(6, timeline.Segments.Count));
            int h = HeaderH + visibleRows * RowH + S(8);
            ClientSize = new Size(PopupWidth, h);
            sc.Fit();
            if (!anchor.IsEmpty) Place();
        }

        public void RefreshView()
        {
            ResizeForContent();
            Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        void SyncChrome() => chrome.Sync(this, s, S(10));
        protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); SyncChrome(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) SyncChrome(); else chrome.Hide(); }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SyncChrome();
            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        // anchorScreen: where the Parts button is on screen, when the caller knows it better than the control does
        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = "parts", Rectangle? anchorScreen = null)
        {
            PopupMenu.RegisterOpen(this);
            ownerCtrl = owner;
            triggerId = trigger;
            anchor = anchorScreen ?? (owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient);
            SetScale(Dpi.ForRect(anchor));
            ResizeForContent();
            Place();
            var form = owner?.FindForm();
            if (form != null) Owner = form is OverlayWindow ? form.Owner : form;
            int dy = opensAbove ? SlidePx : -SlidePx;
            Opacity = Motion.AnimationsEnabled ? 0.01 : 1.0;
            Location = new Point(restLoc.X, restLoc.Y + (Motion.AnimationsEnabled ? dy : 0));
            Show();
            Activate();
            Focus();
            Motion.To(this, "pop", 0f, 1f, Motion.PopupMs, v =>
            {
                if (IsDisposed || closing) return;
                Opacity = Math.Max(0.01, v);
                Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(dy * (1f - v)));
            }, Motion.EaseOut, allowHidden: true);
        }

        void Place()
        {
            if (anchor.IsEmpty) return;
            var wa = Screen.FromRectangle(anchor).WorkingArea;
            int gap = S(6);
            int x = Math.Max(wa.Left + gap, Math.Min(anchor.Right - Width, wa.Right - Width - gap));
            int y = anchor.Top - gap - Height;
            opensAbove = y >= wa.Top + gap;
            if (!opensAbove) y = Math.Min(wa.Bottom - Height - gap, anchor.Bottom + gap);
            x = Math.Max(wa.Left + gap, Math.Min(anchor.Left + anchor.Width / 2 - Width / 2, wa.Right - Width - gap));
            restLoc = new Point(x, y);
            Location = restLoc;
        }

        public void ClosePopup()
        {
            if (closing || IsDisposed) return;
            closing = true;
            hint.Cancel();
            PopupMenu.NotifyClosed(this, ownerCtrl, triggerId);
            Motion.Cancel(this, "pop");
            if (Visible && allowDeactivateClose && Motion.AnimationsEnabled)
            {
                int dy = opensAbove ? SlidePx : -SlidePx;
                float startOp = (float)Opacity;
                Motion.To(this, "close", 0f, 1f, 130, v =>
                {
                    if (IsDisposed) return;
                    Opacity = Math.Max(0.01, startOp * (1f - v));
                    if (!restLoc.IsEmpty) Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(dy * v));
                }, Motion.EaseOut, () => { if (!IsDisposed) Close(); }, allowHidden: true);
                return;
            }
            Close();
        }

        internal Func<Point> CursorSource = () => Cursor.Position;
        internal Func<IntPtr> ForegroundSource = Native.GetForegroundWindow;

        // Where focus went decides, the same rule the queue uses: still on the popup it stays; Blend took focus
        // (the bar, the video) while the pointer is on the popup, its button or the gap between them, so it takes
        // focus back and stays open; anywhere else was a click outside or another app, so it closes.
        // (Clicks elsewhere on Blend close it through the bars and the video, which know the popup is open.)
        public static bool ShouldCloseOnFocusLost(bool onPopup, bool onBlend, bool pointerNear) =>
            QueuePopup.OnFocusLost(onPopup, onBlend, pointerNear) == QueuePopup.FocusLoss.Close;

        // the popup, a margin around it that bridges the gap to the bar, and the button that opened it
        public bool PointerNear(Point screen)
        {
            var near = Rectangle.Inflate(Bounds, S(10), S(10));
            return near.Contains(screen) || (!anchor.IsEmpty && anchor.Contains(screen));
        }

        // the bars and the popup count as one surface: while Sections is open the bars stay up
        public static bool HoldsBars(PartsPopup p) => p != null && !p.IsClosingOrDisposed;

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // look once Windows has settled on the next window
            if (allowDeactivateClose && !closing && IsHandleCreated) BeginInvoke((Action)CheckFocus);
        }

        void CheckFocus()
        {
            if (closing || IsDisposed || !allowDeactivateClose) return;
            IntPtr fg = ForegroundSource();
            bool onBlend = fg == IntPtr.Zero;
            if (!onBlend)
            {
                Native.GetWindowThreadProcessId(fg, out int pid);
                using (var me = Process.GetCurrentProcess()) onBlend = pid == me.Id;
            }
            bool onPopup = IsHandleCreated && fg == Handle;
            if (ShouldCloseOnFocusLost(onPopup, onBlend, PointerNear(CursorSource()))) { ClosePopup(); return; }
            if (!onPopup) { Activate(); Focus(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { ClosePopup(); return true; }
            if ((keyData == Keys.Delete || keyData == Keys.Back) && timeline.Selected >= 0) { Press("del:" + timeline.Selected); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void BuildHits()
        {
            hits.Clear();
            var lr = ListRect();
            int barPad = ListContentH > lr.Height ? S(10) : 0;
            int py = lr.Y - sc.Value;
            for (int i = 0; i < timeline.Segments.Count; i++)
            {
                var row = new Rectangle(lr.X, py, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y - RowH && row.Top <= lr.Bottom + RowH)
                {
                    int bx = row.Right - S(4);
                    int bw = S(24), bh = S(24), by = row.Y + (row.Height - bh) / 2;
                    bx -= bw; hits["del:" + i] = new Rectangle(bx, by, bw, bh);
                    bx -= S(3) + bw; hits["down:" + i] = new Rectangle(bx, by, bw, bh);
                    bx -= S(2) + bw; hits["up:" + i] = new Rectangle(bx, by, bw, bh);
                    bx -= S(6) + S(44); hits["keep:" + i] = new Rectangle(bx, by, S(44), bh);
                    bx -= S(4) + S(46); hits["vol:" + i] = new Rectangle(bx, by, S(46), bh);
                    hits["part:" + i] = new Rectangle(row.X, row.Y, bx - S(4) - row.X, row.Height);
                }
                py += RowH;
            }
        }

        string HitAt(Point p)
        {
            BuildHits();
            if (!ListRect().Contains(p)) return null;
            // the small buttons win over the row under them
            foreach (var kv in hits)
                if (!kv.Key.StartsWith("part:") && kv.Value.Contains(p)) return kv.Key;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("part:") && kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        string Tip(string key)
        {
            if (key == null) return null;
            if (key.StartsWith("up:")) return "Move section earlier in the export";
            if (key.StartsWith("down:")) return "Move section later in the export";
            if (key.StartsWith("del:")) return int.TryParse(key.Substring(4), out int d) && timeline.CanRemove(d) ? "Delete this section" : "Keep at least one section";
            if (key.StartsWith("keep:")) return "Keep or cut this section";
            if (key.StartsWith("vol:")) return "Click to mute section, scroll to adjust volume, right-click to reset";
            return null;
        }

        public void Press(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            bool changed = false;
            if (key.StartsWith("part:") && int.TryParse(key.Substring(5), out int pi)) SelectPart?.Invoke(pi);
            else if (key.StartsWith("keep:") && int.TryParse(key.Substring(5), out int ki)) changed = history.Do("Keep or cut", () => timeline.ToggleKeep(ki));
            else if (key.StartsWith("vol:") && int.TryParse(key.Substring(4), out int vi) && vi >= 0 && vi < timeline.Segments.Count)
            {
                int segId = timeline.Segments[vi].Id;
                changed = history.Do("Section mute", () => timeline.Audio.ToggleSectionMute(segId));
            }
            else if (key.StartsWith("up:") && int.TryParse(key.Substring(3), out int ui)) changed = history.Do("Move part", () => timeline.Move(ui, ui - 1));
            else if (key.StartsWith("down:") && int.TryParse(key.Substring(5), out int di)) changed = history.Do("Move part", () => timeline.Move(di, di + 1));
            else if (key.StartsWith("del:") && int.TryParse(key.Substring(4), out int xi)) changed = history.Do("Delete part", () => timeline.RemoveSegment(xi));
            if (changed) TimelineChanged?.Invoke();
            RefreshView();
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
            Theme.FillGradient(g, surface, Color.FromArgb(236, Theme.GlassTop), Color.FromArgb(236, Theme.GlassBottom), S(10));

            // header: Sections, and what the export will hold
            int pad = S(14);
            TextRenderer.DrawText(g, "Sections", fTitle, new Rectangle(pad, 0, S(120), HeaderH), Theme.Text, Ux.L);
            string summary = timeline.KeptCount + " kept, " + BottomBar.Time(timeline.KeptDuration);
            TextRenderer.DrawText(g, summary, fSmall, new Rectangle(S(90), 0, Width - S(90) - pad, HeaderH), Theme.Accent, Ux.R);

            var lr = ListRect();
            g.SetClip(lr);
            int barPad = ListContentH > lr.Height ? S(10) : 0;
            if (hoverRowAlpha > 0.01f)
            {
                var hr = new RectangleF(lr.X, lr.Y + hoverRowY - sc.Value, lr.Width - barPad, RowH - S(4));
                Theme.Fill(g, hr, Color.FromArgb((int)Math.Round(255 * hoverRowAlpha), Theme.CardHi), S(7));
                Surface.DrawSpecularRim(g, hr, S(7), Color.FromArgb((int)Math.Round(46 * hoverRowAlpha), 255, 255, 255), Color.FromArgb((int)Math.Round(10 * hoverRowAlpha), 255, 255, 255), Math.Max(1f, 0.9f * s));
            }
            int py = lr.Y - sc.Value;
            for (int i = 0; i < timeline.Segments.Count; i++)
            {
                var seg = timeline.Segments[i];
                var row = new Rectangle(lr.X, py, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y && row.Top <= lr.Bottom)
                {
                    bool sel = i == timeline.Selected;
                    bool hot = hover == "part:" + i || dragPart == i;
                    Theme.Fill(g, row, sel ? Theme.MenuHi : Color.FromArgb(hot ? 70 : 150, Theme.CardSoft), S(7));
                    if (sel)
                    {
                        Theme.FillGradient(g, row, Color.FromArgb(24, Theme.Accent), Color.FromArgb(10, Theme.Accent), S(7));
                        Theme.DrawTopHighlight(g, row, S(7));
                        Theme.Stroke(g, row, Theme.Accent, S(7), Math.Max(1, s));
                    }
                    if (dragMoved && dragPart == i)
                    {
                        Theme.Fill(g, row, Color.FromArgb(36, Theme.Accent), S(7));
                        Theme.Stroke(g, row, Theme.Accent, S(7), Math.Max(1.5f, 1.5f * s));
                    }
    

                    // the order the export plays them in
                    var badgeR = new Rectangle(row.X + S(8), row.Y + (row.Height - S(20)) / 2, S(28), S(20));
                    Theme.Fill(g, badgeR, seg.Keep ? Theme.AccentSoft : Theme.Card, S(5));
                    TextRenderer.DrawText(g, (i + 1).ToString(), fBold, badgeR, seg.Keep ? Theme.Accent : Theme.Dim, Ux.C);

                    string times = BottomBar.Time(seg.Start) + " to " + BottomBar.Time(seg.End);
                    int tx = badgeR.Right + S(8);
                    int tw = hits.TryGetValue("vol:" + i, out var vr) ? vr.Left - tx - S(4) : hits.TryGetValue("keep:" + i, out var kr) ? kr.Left - tx - S(4) : S(140);
                    var tr = new Rectangle(tx, row.Y + S(3), Math.Max(20, tw), row.Height / 2 - S(2));
                    TextRenderer.DrawText(g, times, fBody, tr, seg.Keep ? Theme.Text : Theme.Dim, Ux.L);
                    TextRenderer.DrawText(g, BottomBar.Time(seg.Duration) + (seg.Keep ? "" : ", cut"), fSmall,
                        new Rectangle(tx, row.Y + row.Height / 2, Math.Max(20, tw), row.Height / 2 - S(3)), Theme.Sub, Ux.L);

                    double secGain = timeline.Audio.GetSectionGain(seg.Id);
                    bool secMuted = timeline.Audio.IsSectionMuted(seg.Id);
                    bool secCustom = !secMuted && Math.Abs(secGain - EditAudio.DefaultGain) > 0.005;
                    string volLabel = secMuted ? "Muted" : ((int)Math.Round(secGain * 100.0)) + "%";
                    DrawMiniBtn("vol:" + i, volLabel, g, secCustom, secMuted, true);
                    DrawMiniBtn("keep:" + i, seg.Keep ? "Keep" : "Cut", g, seg.Keep, !seg.Keep, true);
                    DrawMiniGlyph("up:" + i, Theme.GChevronUp, g, i > 0);
                    DrawMiniGlyph("down:" + i, Theme.GChevronDown, g, i < timeline.Segments.Count - 1);
                    DrawMiniGlyph("del:" + i, Theme.GDelete, g, timeline.CanRemove(i), timeline.CanRemove(i) && hover == "del:" + i);
                }
                py += RowH;
            }
            sc.DrawBar(g);
            g.ResetClip();

            Surface.DrawSpecularRim(g, surface, S(10), Theme.GlassRimTop, Theme.GlassRimBottom, Math.Max(1f, s));
        }

        void DrawMiniGlyph(string key, string glyph, Graphics g, bool enabled, bool warn = false)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            bool hot = enabled && hover == key;
            bool down = enabled && pressed == key;
            var rr = down ? new Rectangle(r.X, r.Y + Math.Max(1, S(1)), r.Width, r.Height) : r;
            if (warn) Theme.Fill(g, rr, Color.FromArgb(down ? 95 : 60, Theme.Red), S(5));
            else if (hot || down) Theme.Fill(g, rr, down ? Theme.CardPress : Theme.CardHi, S(5));
            Theme.Glyph(g, glyph, fGlyph, rr, !enabled ? Theme.Track : warn ? Theme.Red : hot ? Theme.Text : Theme.Sub);
        }

        void DrawMiniBtn(string key, string text, Graphics g, bool active, bool warn, bool enabled)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            bool hot = enabled && hover == key;
            bool down = enabled && pressed == key;
            var rr = down ? new Rectangle(r.X, r.Y + Math.Max(1, S(1)), r.Width, r.Height) : r;
            Color bg = !enabled ? Color.Transparent : warn ? Color.FromArgb(down ? 95 : 60, Theme.Red) : active ? Theme.AccentSoft : down ? Theme.CardPress : hot ? Theme.CardHi : Theme.Card;
            Color fg = !enabled ? Theme.Track : warn ? Theme.Red : active ? Theme.Accent : hot ? Theme.Text : Theme.Sub;
            if (bg != Color.Transparent) Theme.Fill(g, rr, bg, S(5));
            TextRenderer.DrawText(g, text, fSmall, rr, fg, Ux.C);
        }

        // one translucent pill glides to the hovered row (its buttons count as the row) and fades in and out
        void AnimateRowHover(string key)
        {
            int idx = -1;
            if (key != null) int.TryParse(key.Substring(key.IndexOf(':') + 1), out idx);
            if (idx >= 0 && idx < timeline.Segments.Count)
            {
                float targetY = idx * RowH;
                if (hoverRowAlpha < 0.05f) { Motion.Cancel(this, "hry"); hoverRowY = targetY; }
                else Motion.SpringTo(this, "hry", hoverRowY, targetY, v => { hoverRowY = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.82f, epsilon: 0.2f, allowHidden: true);
                Motion.To(this, "hra", hoverRowAlpha, 1f, Motion.HoverMs, v => { hoverRowAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
            }
            else Motion.To(this, "hra", hoverRowAlpha, 0f, Motion.HoverMs, v => { hoverRowAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            string h = HitAt(e.Location);
            if (h != null && h.StartsWith("vol:") && int.TryParse(h.Substring(4), out int vi) && vi >= 0 && vi < timeline.Segments.Count)
            {
                int segId = timeline.Segments[vi].Id;
                double cur = timeline.Audio.GetSectionGain(segId);
                double step = e.Delta > 0 ? 0.1 : -0.1;
                double next = EditAudio.ClampGain(Math.Round((cur + step) * 10.0) / 10.0);
                if (Math.Abs(next - EditAudio.DefaultGain) <= 0.04) next = EditAudio.DefaultGain;
                if (history.Do("Section volume", () => timeline.Audio.SetSectionGain(segId, next)))
                {
                    TimelineChanged?.Invoke();
                    Invalidate();
                }
                return;
            }
            sc.Wheel(e.Delta, S(48));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            hint.Cancel();
            if (sc.MouseDown(e)) return;
            if (e.Button == MouseButtons.Right)
            {
                string rh = HitAt(e.Location);
                if (rh != null && rh.StartsWith("vol:") && int.TryParse(rh.Substring(4), out int rvi) && rvi >= 0 && rvi < timeline.Segments.Count)
                {
                    int segId = timeline.Segments[rvi].Id;
                    if (history.Do("Reset section volume", () => timeline.Audio.SetSectionGain(segId, EditAudio.DefaultGain)))
                    {
                        TimelineChanged?.Invoke();
                        Invalidate();
                    }
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            string h = HitAt(e.Location);
            pressed = h;
            if (h != null && h.StartsWith("part:") && int.TryParse(h.Substring(5), out int idx))
            {
                dragPart = idx;
                dragStartY = e.Y;
                dragMoved = false;
                Capture = true;
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragPart >= 0)
            {
                if (!dragMoved && Math.Abs(e.Y - dragStartY) > S(6)) dragMoved = true;
                if (dragMoved)
                {
                    var lr = ListRect();
                    int over = Math.Max(0, Math.Min(timeline.Segments.Count - 1, (e.Y - lr.Y + sc.Value) / RowH));
                    if (!history.InGesture) history.Begin("Move part");
                    if (over != dragPart && timeline.Move(dragPart, over))
                    {
                        dragPart = over;
                        TimelineChanged?.Invoke();
                        Invalidate();
                    }
                }
                return;
            }
            if (sc.MouseMove(e)) return;
            string h = HitAt(e.Location);
            if (h != hover)
            {
                hover = h;
                AnimateRowHover(h);
                Cursor = h != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
                if (h != null && hits.TryGetValue(h, out var hr)) hint.Point(this, hr, Tip(h), true); else hint.Cancel();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragPart >= 0)
            {
                int idx = dragPart;
                bool wasDrag = dragMoved;
                dragPart = -1;
                dragMoved = false;
                Capture = false;
                pressed = null;
                if (wasDrag && history.End()) TimelineChanged?.Invoke();
                if (!wasDrag) Press("part:" + idx);
                Invalidate();
                return;
            }
            if (sc.MouseUp(e)) return;
            string was = pressed;
            pressed = null;
            if (e.Button == MouseButtons.Left && was != null && was == HitAt(e.Location)) Press(was);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hint.Cancel(); if (hover != null) { hover = null; AnimateRowHover(null); Invalidate(); } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); sc.Dispose(); chrome.Dispose(); hint.Dispose(); fTitle.Dispose(); fBold.Dispose(); fBody.Dispose(); fSmall.Dispose(); fGlyph.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
