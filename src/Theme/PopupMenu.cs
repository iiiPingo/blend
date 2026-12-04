using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

// Copied from Minibar (DimmingUi.cs PopupMenu): rounded custom-drawn popup instead of a boxy ContextMenuStrip.
namespace Blend
{
    sealed class PopupItem
    {
        public string Text;
        public bool Selected;
        public Action Click;
    }

    // Modern rounded popup dropdown replacing boxy ContextMenuStrip: matches Dark/OLED/Light themes,
    // embedded Lexend font, pill hover rows, hand-drawn accent checkmark, SmoothScroller, keyboard + 100ms fade.
    sealed class PopupMenu : Form
    {
        static PopupMenu current;
        static Control lastClosedOwner;
        static string lastClosedTrigger;
        static long lastClosedMs = long.MinValue / 2;
        static readonly Stopwatch popupClock = Stopwatch.StartNew();

        readonly float s;
        readonly List<PopupItem> items;
        readonly Font fItem, fSel;
        readonly SmoothScroller sc;
        readonly Timer fade = new Timer { Interval = 15 };
        Control ownerCtrl;
        string triggerId;
        int hover = -1, keyIdx = -1;
        bool closing, allowDeactivateClose = true;

        int S(float v) => (int)Math.Round(v * s);
        int Pad => S(6);
        int RowH => S(32);
        int ContentH => Pad * 2 + items.Count * RowH;
        bool Scrollable => ContentH > Height;

        public PopupMenu(float scale, IEnumerable<PopupItem> entries, int maxVisibleRows = 9, int minWidthPx = 0)
        {
            s = scale;
            items = entries != null ? new List<PopupItem>(entries) : new List<PopupItem>();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            fItem = Theme.Ui(9.5f);
            fSel = Theme.UiSemi(9.5f);

            int maxTw = S(64);
            using (var g = CreateGraphics())
            {
                foreach (var it in items)
                {
                    int w = TextRenderer.MeasureText(g, it.Text ?? "", it.Selected ? fSel : fItem,
                        new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                    if (w > maxTw) maxTw = w;
                }
            }

            int shownRows = Math.Max(1, Math.Min(items.Count, maxVisibleRows));
            int h = Pad * 2 + shownRows * RowH;
            bool needScroll = items.Count > maxVisibleRows;
            int wPx = Math.Max(minWidthPx, maxTw + S(52) + (needScroll ? S(10) : 0));
            ClientSize = new Size(wPx, h);

            sc = new SmoothScroller(this, () => ContentH - Height) { S = v => S(v) };
            fade.Tick += (o, e) =>
            {
                double next = Opacity + 0.16;   // ~100 ms fade-in
                if (next >= 1.0) { next = 1.0; fade.Stop(); }
                Opacity = next;
            };

            keyIdx = items.FindIndex(x => x.Selected);
            if (keyIdx >= 0 && needScroll)
            {
                int targetScroll = keyIdx * RowH - (h - RowH) / 2 + Pad;
                sc.JumpTo(targetScroll);
            }
            BackColor = Theme.Bg;
        }

        public static void CloseCurrent()
        {
            if (current != null && !current.IsDisposed) current.CloseMenu();
        }

        public static bool ShouldSwallowTrigger(Control owner, string trigger, long? nowMs = null, int windowMs = 280)
        {
            if (string.IsNullOrEmpty(trigger)) return false;
            if (current != null && !current.closing && !current.IsDisposed && current.ownerCtrl == owner &&
                string.Equals(current.triggerId, trigger, StringComparison.Ordinal))
            {
                current.CloseMenu();
                lastClosedOwner = null;
                lastClosedTrigger = null;
                return true;
            }
            long now = nowMs ?? popupClock.ElapsedMilliseconds;
            if (lastClosedOwner == owner && string.Equals(lastClosedTrigger, trigger, StringComparison.Ordinal) &&
                now - lastClosedMs >= 0 && now - lastClosedMs < windowMs)
            {
                lastClosedOwner = null;
                lastClosedTrigger = null;
                return true;
            }
            return false;
        }

        public static void RecordClosedForTest(Control owner, string trigger, long closedAtMs)
        {
            lastClosedOwner = owner;
            lastClosedTrigger = trigger;
            lastClosedMs = closedAtMs;
        }

        public IReadOnlyList<PopupItem> ItemsForTest => items;
        public int HoverIndexForTest { get => hover; set { hover = value; Invalidate(); } }
        public int KeyIndexForTest => keyIdx;
        public int ScrollValueForTest => sc.Value;

        public void DisableAutoCloseForTest() { allowDeactivateClose = false; }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;  // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
            if (Environment.OSVersion.Version.Build < 22000)
            {
                try
                {
                    using (var p = Theme.Round(new RectangleF(0, 0, Width, Height), S(10)))
                        Region = new Region(p);
                }
                catch { }
            }
        }

        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = null)
        {
            CloseCurrent();
            current = this;
            ownerCtrl = owner;
            triggerId = trigger;
            lastClosedOwner = null;
            lastClosedTrigger = null;
            var screenAnchor = owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient;
            var wa = Screen.FromRectangle(screenAnchor).WorkingArea;
            int gap = S(5);
            int x = Math.Max(wa.Left + gap, Math.Min(screenAnchor.Left, wa.Right - Width - gap));
            int y = screenAnchor.Bottom + gap;
            if (y + Height > wa.Bottom - gap && screenAnchor.Top - gap - Height >= wa.Top + gap)
                y = screenAnchor.Top - gap - Height;
            else if (y + Height > wa.Bottom - gap)
                y = Math.Max(wa.Top + gap, wa.Bottom - Height - gap);

            Location = new Point(x, y);
            Opacity = 0;
            Show();
            Activate();
            Focus();
            fade.Start();
        }

        public void ShowForTest(int hoverIndex = -1)
        {
            allowDeactivateClose = false;
            hover = hoverIndex;
            fade.Stop();
            Opacity = 1;
            Show();
        }

        public void CloseMenu()
        {
            if (closing || IsDisposed) return;
            closing = true;
            if (current == this) current = null;
            if (ownerCtrl != null && !string.IsNullOrEmpty(triggerId))
            {
                lastClosedOwner = ownerCtrl;
                lastClosedTrigger = triggerId;
                lastClosedMs = popupClock.ElapsedMilliseconds;
            }
            fade.Stop();
            Close();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (allowDeactivateClose && !closing && IsHandleCreated)
                BeginInvoke((Action)(() => CloseMenu()));
        }

        int ItemAt(Point p)
        {
            if (Scrollable && p.X >= Width - S(12)) return -1;
            if (p.X < Pad || p.X >= Width - Pad) return -1;
            int idx = (p.Y + sc.Value - Pad) / RowH;
            return idx >= 0 && idx < items.Count ? idx : -1;
        }

        void EnsureVisible(int idx)
        {
            if (idx < 0 || idx >= items.Count) return;
            int top = Pad + idx * RowH, bot = top + RowH;
            if (top - sc.Value < Pad) sc.JumpTo(top - Pad);
            else if (bot - sc.Value > Height - Pad) sc.JumpTo(bot - (Height - Pad));
        }

        void ActivateItem(int idx)
        {
            if (idx < 0 || idx >= items.Count) return;
            var act = items[idx].Click;
            CloseMenu();
            act?.Invoke();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            float rad = S(10);
            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.Fill(g, surface, Theme.MenuBack, rad);

            int rowW = Width - Pad * 2 - (Scrollable ? S(8) : 0);
            int active = hover >= 0 ? hover : keyIdx;
            int y = Pad - sc.Value;
            for (int i = 0; i < items.Count; i++)
            {
                var rr = new Rectangle(Pad, y, rowW, RowH);
                if (rr.Bottom >= 0 && rr.Top <= Height)
                {
                    var it = items[i];
                    if (i == active)
                        Theme.Fill(g, rr, Theme.MenuHi, S(6));
                    else if (it.Selected)
                        Theme.Fill(g, rr, Color.FromArgb(20, Theme.Accent), S(6));

                    if (it.Selected)
                    {
                        float cx = rr.X + S(13), cy = rr.Y + rr.Height / 2f;
                        using (var pen = new Pen(Theme.Accent, Math.Max(1.6f, s * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(pen, new[] { new PointF(cx - S(4.2f), cy + S(0.4f)), new PointF(cx - S(1.2f), cy + S(3.3f)), new PointF(cx + S(4.4f), cy - S(3.0f)) });
                    }

                    var tr = Rectangle.FromLTRB(rr.X + S(27), rr.Y, rr.Right - S(10), rr.Bottom);
                    TextRenderer.DrawText(g, it.Text ?? "", it.Selected ? fSel : fItem, tr, it.Selected ? Theme.Accent : Theme.Text, Ux.L);
                }
                y += RowH;
            }

            if (Scrollable)
            {
                g.SetClip(new Rectangle(0, Pad, Width, Height - Pad * 2));
                sc.DrawBar(g);
                g.ResetClip();
            }

            Color border = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Theme.Stroke(g, surface, border, rad, Math.Max(1, s));
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); sc.MouseDown(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) { if (hover != -1) { hover = -1; Invalidate(); } Cursor = Cursors.Default; return; }
            int h = ItemAt(e.Location);
            if (h != hover)
            {
                hover = h;
                if (h >= 0) keyIdx = h;
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sc.MouseUp(e)) return;
            if (e.Button != MouseButtons.Left) return;
            int idx = ItemAt(e.Location);
            if (idx >= 0) ActivateItem(idx);
        }

        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != -1) { hover = -1; Cursor = Cursors.Default; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(64)); }

        protected override bool IsInputKey(Keys k) =>
            k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { CloseMenu(); e.Handled = true; return; }
            if (items.Count == 0) return;
            if (e.KeyCode == Keys.Down) { hover = -1; keyIdx = keyIdx < 0 ? 0 : Math.Min(items.Count - 1, keyIdx + 1); EnsureVisible(keyIdx); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { hover = -1; keyIdx = keyIdx <= 0 ? 0 : keyIdx - 1; EnsureVisible(keyIdx); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { hover = -1; keyIdx = 0; EnsureVisible(keyIdx); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.End) { hover = -1; keyIdx = items.Count - 1; EnsureVisible(keyIdx); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                int idx = hover >= 0 ? hover : keyIdx;
                if (idx >= 0) ActivateItem(idx);
                e.Handled = true;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (current == this) current = null;
                fade.Dispose();
                sc.Dispose();
                fItem.Dispose();
                fSel.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
