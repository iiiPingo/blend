using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Floating Dark/OLED Editor panel opened by the single Editor button on the bottom bar.
    // Holds trim controls (Start/End), Split, Keep/Cut, Delete, Crop toggle, reorderable Parts list, and Export.
    sealed class EditorPopup : Form, IBlendPopup
    {
        readonly float s;
        readonly EditTimeline timeline;
        readonly Func<double> getDuration;
        readonly Func<bool> getSnapKf, getCropOn;
        readonly HintWindow hint;
        readonly SmoothScroller sc;
        readonly Timer fade = new Timer { Interval = 15 };
        readonly Font fTitle, fBold, fBody, fSmall;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();

        Control ownerCtrl;
        string triggerId, hover, pressed;
        Rectangle anchor;
        bool closing, allowDeactivateClose = true;
        int dragPart = -1, dragStartY;
        bool dragMoved;

        public event Action MarkIn, MarkOut, SplitSegment, ToggleKeepCurrent, DeleteCurrent, CropToggle, SnapToggle, ResetAll, ExitEditor, OpenExport, TimelineChanged;
        public event Action<int> SelectPart;

        public EditorPopup(float scale, EditTimeline timeline, Func<double> getDuration, Func<bool> getSnapKf, Func<bool> getCropOn)
        {
            s = scale;
            this.timeline = timeline;
            this.getDuration = getDuration;
            this.getSnapKf = getSnapKf;
            this.getCropOn = getCropOn;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            fTitle = Theme.UiSemi(10.5f);
            fBold = Theme.UiSemi(9f);
            fBody = Theme.Ui(9f);
            fSmall = Theme.Ui(8.25f);
            hint = new HintWindow(scale);
            sc = new SmoothScroller(this, () => ListContentH - ListRect().Height) { S = v => S(v) };
            fade.Tick += (o, e) => { double n = Opacity + 0.16; if (n >= 1) { n = 1; fade.Stop(); } Opacity = n; };
            ResizeForContent();
        }

        int S(float v) => (int)Math.Round(v * s);
        int PopupWidth => S(404);
        int HeaderH => S(40);
        int ToolsH => S(76);
        int FooterH => S(50);
        int RowH => S(40);
        int ListContentH => Math.Max(1, timeline.Segments.Count) * RowH;
        Rectangle ListRect() => new Rectangle(S(10), HeaderH + ToolsH + S(4), Width - S(20), Math.Max(RowH, Height - HeaderH - ToolsH - FooterH - S(8)));

        public Control OwnerCtrl => ownerCtrl;
        public string TriggerId => triggerId;
        public bool IsClosingOrDisposed => closing || IsDisposed;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { BuildHits(); return hits; } }
        public void DisableAutoCloseForTest() => allowDeactivateClose = false;
        public void Wheel(int delta) => sc.Wheel(delta, S(48));

        public void ResizeForContent()
        {
            int visibleRows = Math.Max(1, Math.Min(6, timeline.Segments.Count));
            int h = HeaderH + ToolsH + visibleRows * RowH + FooterH + S(12);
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
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
        }

        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = "edit")
        {
            PopupMenu.RegisterOpen(this);
            ownerCtrl = owner;
            triggerId = trigger;
            anchor = owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient;
            ResizeForContent();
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
            hint.Cancel();
            PopupMenu.NotifyClosed(this, ownerCtrl, triggerId);
            fade.Stop();
            Close();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (allowDeactivateClose && !closing && IsHandleCreated) BeginInvoke((Action)ClosePopup);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { ClosePopup(); return true; }
            if (keyData == Keys.Delete || keyData == Keys.Back) { Press("delpart"); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void BuildHits()
        {
            hits.Clear();
            int pad = S(12), innerW = Width - pad * 2;
            hits["exit"] = new Rectangle(Width - pad - S(72), S(8), S(72), S(26));

            // Row A: Start, End, Split
            int y1 = HeaderH + S(2), h1 = S(30), gap = S(6);
            int wStart = (innerW - gap * 2) * 38 / 100;
            int wEnd = (innerW - gap * 2) * 38 / 100;
            int wSplit = innerW - gap * 2 - wStart - wEnd;
            hits["setin"] = new Rectangle(pad, y1, wStart, h1);
            hits["setout"] = new Rectangle(pad + wStart + gap, y1, wEnd, h1);
            hits["split"] = new Rectangle(pad + wStart + wEnd + gap * 2, y1, wSplit, h1);

            // Row B: Keep/Cut, Delete, Crop frame, Snap KF, Reset
            int y2 = y1 + h1 + S(6);
            var row2 = new[]
            {
                ("keep", 56), ("delpart", 62), ("cropedit", 92), ("snapkf", 72), ("editreset", innerW - S(56 + 62 + 92 + 72) - gap * 4)
            };
            int rx = pad;
            foreach (var r in row2)
            {
                int w = r.Item2 == row2[4].Item2 ? r.Item2 : S(r.Item2);
                hits[r.Item1] = new Rectangle(rx, y2, w, h1);
                rx += w + gap;
            }

            // Reorderable Parts List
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
                    hits["part:" + i] = new Rectangle(row.X, row.Y, bx - S(4) - row.X, row.Height);
                }
                py += RowH;
            }

            // Footer Export CTA
            hits["export"] = new Rectangle(pad, Height - FooterH + S(9), innerW, S(34));
        }

        string HitAt(Point p)
        {
            BuildHits();
            // Prioritise small action buttons over row body
            foreach (var kv in hits)
                if (!kv.Key.StartsWith("part:") && kv.Value.Contains(p)) return kv.Key;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("part:") && ListRect().Contains(p) && kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        string Tip(string key)
        {
            switch (key)
            {
                case "setin": return "Set start to current time";
                case "setout": return "Set end to current time";
                case "split": return "Split at current time";
                case "keep": return "Toggle keeping or cutting this part";
                case "delpart": return timeline.CanRemove() ? "Delete selected part" : "Keep at least one part";
                case "cropedit": return "Open crop frame over the video";
                case "snapkf": return "Snap cuts to keyframes for clean lossless copy";
                case "editreset": return "Reset all cuts";
                case "exit": return "Close edit mode on the timeline";
                case "export": return timeline.KeptCount > 0 ? "Open export and video shrinker" : "Keep at least one part to export";
                default:
                    if (key != null && key.StartsWith("up:")) return "Move part earlier";
                    if (key != null && key.StartsWith("down:")) return "Move part later";
                    if (key != null && key.StartsWith("del:")) return "Delete part";
                    return null;
            }
        }

        public void Press(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            switch (key)
            {
                case "setin": MarkIn?.Invoke(); break;
                case "setout": MarkOut?.Invoke(); break;
                case "split": SplitSegment?.Invoke(); break;
                case "keep": ToggleKeepCurrent?.Invoke(); break;
                case "delpart": DeleteCurrent?.Invoke(); break;
                case "cropedit": ClosePopup(); CropToggle?.Invoke(); return;
                case "snapkf": SnapToggle?.Invoke(); break;
                case "editreset": ResetAll?.Invoke(); break;
                case "exit": ClosePopup(); ExitEditor?.Invoke(); return;
                case "export": if (timeline.KeptCount > 0) { ClosePopup(); OpenExport?.Invoke(); } return;
                default:
                    if (key.StartsWith("part:") && int.TryParse(key.Substring(5), out int pi)) SelectPart?.Invoke(pi);
                    else if (key.StartsWith("keep:") && int.TryParse(key.Substring(5), out int ki)) { timeline.ToggleKeep(ki); TimelineChanged?.Invoke(); }
                    else if (key.StartsWith("up:") && int.TryParse(key.Substring(3), out int ui)) { timeline.Move(ui, ui - 1); TimelineChanged?.Invoke(); }
                    else if (key.StartsWith("down:") && int.TryParse(key.Substring(5), out int di)) { timeline.Move(di, di + 1); TimelineChanged?.Invoke(); }
                    else if (key.StartsWith("del:") && int.TryParse(key.Substring(4), out int xi)) { timeline.RemoveSegment(xi); TimelineChanged?.Invoke(); }
                    break;
            }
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

            // Header
            int pad = S(12);
            TextRenderer.DrawText(g, "Editor", fTitle, new Rectangle(pad, S(8), S(80), S(26)), Theme.Text, Ux.L);
            string summary = timeline.KeptCount + " kept · " + BottomBar.Time(timeline.KeptDuration);
            TextRenderer.DrawText(g, summary, fSmall, new Rectangle(S(78), S(8), hits["exit"].Left - S(84), S(26)), Theme.Accent, Ux.R);
            DrawPill("exit", "Exit editor", g, false, false, false, true);

            // Row A & B buttons
            var cur = timeline.Current;
            double dur = Math.Max(timeline.TotalDuration, getDuration?.Invoke() ?? 0);
            DrawPill("setin", "Start " + BottomBar.Time(cur?.Start ?? 0), g, false, false, false, true);
            DrawPill("setout", "End " + BottomBar.Time(cur?.End ?? dur), g, false, false, false, true);
            DrawPill("split", "Split", g, false, false, false, true);
            bool kept = cur == null || cur.Keep;
            DrawPill("keep", kept ? "Keep" : "Cut", g, kept, false, !kept, true);
            DrawPill("delpart", "Delete", g, false, false, false, timeline.CanRemove());
            bool cropOn = getCropOn?.Invoke() ?? false;
            DrawPill("cropedit", cropOn ? "Crop on" : "Crop frame", g, cropOn, false, false, true);
            DrawPill("snapkf", "Snap KF", g, getSnapKf?.Invoke() ?? true, false, false, true);
            DrawPill("editreset", "Reset", g, false, false, false, true);

            // Parts list
            var lr = ListRect();
            g.SetClip(lr);
            int barPad = ListContentH > lr.Height ? S(10) : 0;
            int py = lr.Y - sc.Value;
            for (int i = 0; i < timeline.Segments.Count; i++)
            {
                var seg = timeline.Segments[i];
                var row = new Rectangle(lr.X, py, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y && row.Top <= lr.Bottom)
                {
                    bool sel = i == timeline.Selected;
                    bool hot = hover == "part:" + i || dragPart == i;
                    Theme.Fill(g, row, sel ? Theme.MenuHi : hot ? Theme.CardHi : Theme.CardSoft, S(7));
                    if (sel) Theme.Stroke(g, row, Theme.Accent, S(7), Math.Max(1, s));

                    // Order badge #1
                    var badgeR = new Rectangle(row.X + S(8), row.Y + (row.Height - S(20)) / 2, S(28), S(20));
                    Theme.Fill(g, badgeR, seg.Keep ? Theme.AccentSoft : Theme.Card, S(5));
                    TextRenderer.DrawText(g, "#" + (i + 1), fBold, badgeR, seg.Keep ? Theme.Accent : Theme.Dim, Ux.C);

                    // Time range + duration
                    string times = BottomBar.Time(seg.Start) + " - " + BottomBar.Time(seg.End);
                    string durTxt = " (" + BottomBar.Time(seg.Duration) + ")";
                    int tx = badgeR.Right + S(8);
                    int tw = hits.TryGetValue("keep:" + i, out var kr) ? kr.Left - tx - S(4) : S(140);
                    TextRenderer.DrawText(g, times + durTxt, fBody, new Rectangle(tx, row.Y, Math.Max(20, tw), row.Height), seg.Keep ? Theme.Text : Theme.Dim, Ux.L);

                    DrawMiniBtn("keep:" + i, seg.Keep ? "Keep" : "Cut", g, seg.Keep, !seg.Keep, true);
                    DrawMiniBtn("up:" + i, "▲", g, false, false, i > 0);
                    DrawMiniBtn("down:" + i, "▼", g, false, false, i < timeline.Segments.Count - 1);
                    DrawMiniBtn("del:" + i, "×", g, false, timeline.CanRemove(i) && hover == "del:" + i, timeline.CanRemove(i));
                }
                py += RowH;
            }
            sc.DrawBar(g);
            g.ResetClip();

            // Footer separator + Export button
            using (var p = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border))
                g.DrawLine(p, S(10), Height - FooterH, Width - S(10), Height - FooterH);
            bool canExport = timeline.KeptCount > 0;
            DrawPill("export", canExport ? "Export or shrink..." : "Keep at least one part to export", g, false, canExport, false, canExport);

            Theme.Stroke(g, surface, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));
        }

        void DrawPill(string key, string text, Graphics g, bool active, bool primary, bool warn, bool enabled)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            bool hot = enabled && (hover == key || pressed == key);
            Color bg = !enabled ? Theme.CardSoft
                : primary ? (hot ? Theme.AccentHover : Theme.Accent)
                : warn ? Color.FromArgb(hot ? 82 : 48, Theme.Red)
                : active ? Theme.AccentSoft
                : hot ? Theme.CardHi : Theme.Card;
            Color fg = !enabled ? Theme.Dim : primary ? Theme.Ink : warn ? Theme.Red : active ? Theme.Accent : Theme.Text;
            Theme.Fill(g, r, bg, S(7));
            if (!primary) Theme.Stroke(g, r, !enabled ? Theme.Border : active ? Theme.Accent : warn ? Theme.Red : Theme.Hairline, S(7), Math.Max(1, s));
            TextRenderer.DrawText(g, text, primary || active ? fBold : fBody, r, fg, Ux.C);
        }

        void DrawMiniBtn(string key, string text, Graphics g, bool active, bool warn, bool enabled)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            bool hot = enabled && hover == key;
            Color bg = !enabled ? Color.Transparent : warn ? Color.FromArgb(60, Theme.Red) : active ? Theme.AccentSoft : hot ? Theme.CardHi : Theme.Card;
            Color fg = !enabled ? Theme.Track : warn ? Theme.Red : active ? Theme.Accent : hot ? Theme.Text : Theme.Sub;
            if (bg != Color.Transparent) Theme.Fill(g, r, bg, S(5));
            TextRenderer.DrawText(g, text, fSmall, r, fg, Ux.C);
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(48)); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            hint.Cancel();
            if (sc.MouseDown(e)) return;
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

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hint.Cancel(); if (hover != null) { hover = null; Invalidate(); } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fade.Dispose(); sc.Dispose(); hint.Dispose(); fTitle.Dispose(); fBold.Dispose(); fBody.Dispose(); fSmall.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
