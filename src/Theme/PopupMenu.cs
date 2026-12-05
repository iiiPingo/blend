using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

// Grew from Minibar (DimmingUi.cs PopupMenu): rounded custom-drawn popup instead of a boxy ContextMenuStrip.
namespace Blend
{
    enum PopupKind { Item, Link, Back, Header, Separator, Note, Toggle, Stepper, Slider, Swatches }

    sealed class PopupItem
    {
        public PopupKind Kind = PopupKind.Item;
        public string Text;
        public string Detail;                 // dim text on the right (codec, current value)
        public bool Selected;
        public bool KeepOpen;                 // picking it leaves the popup up
        public bool Disabled;                 // shown dim, can't be picked (Undo with nothing to undo)
        public Action Click;

        public Func<bool> On;                 // Toggle
        public Func<string> Value;            // Stepper / Slider: the value as shown
        public Action Minus, Plus, Reset;     // Stepper
        public Func<bool> CanReset;
        public string MinusText, PlusText;
        public double Min, Max, Step = 1;     // Slider
        public Func<double> Number;
        public Action<double> SetNumber;
        public Color[] Colors;                // Swatches
        public Func<Color> Picked;
        public Action<Color> Pick;

        public bool Focusable => Kind != PopupKind.Header && Kind != PopupKind.Separator && Kind != PopupKind.Note && !Disabled;

        public static PopupItem Header(string text) => new PopupItem { Kind = PopupKind.Header, Text = text };
        public static PopupItem Line() => new PopupItem { Kind = PopupKind.Separator };
        public static PopupItem Note(string text) => new PopupItem { Kind = PopupKind.Note, Text = text };
        public static PopupItem Back(string title, Action back) => new PopupItem { Kind = PopupKind.Back, Text = title, Click = back };
        public static PopupItem Link(string text, string detail, Action open) => new PopupItem { Kind = PopupKind.Link, Text = text, Detail = detail, Click = open };
        public static PopupItem Switch(string text, Func<bool> on, Action flip) => new PopupItem { Kind = PopupKind.Toggle, Text = text, On = on, Click = flip };
        public static PopupItem Stepper(string text, Func<string> value, string minusText, string plusText, Action minus, Action plus, Action reset, Func<bool> canReset) =>
            new PopupItem { Kind = PopupKind.Stepper, Text = text, Value = value, MinusText = minusText, PlusText = plusText, Minus = minus, Plus = plus, Reset = reset, CanReset = canReset };
        public static PopupItem Slider(string text, double min, double max, double step, Func<double> get, Action<double> set, Func<string> value) =>
            new PopupItem { Kind = PopupKind.Slider, Text = text, Min = min, Max = max, Step = step, Number = get, SetNumber = set, Value = value };
        public static PopupItem Swatches(string text, Color[] colors, Func<Color> picked, Action<Color> pick) =>
            new PopupItem { Kind = PopupKind.Swatches, Text = text, Colors = colors, Picked = picked, Pick = pick };
    }

    interface IBlendPopup
    {
        Rectangle Bounds { get; }
        Control OwnerCtrl { get; }
        string TriggerId { get; }
        bool IsClosingOrDisposed { get; }
        void ClosePopup();
        void Wheel(int delta);
    }

    // Custom-drawn popup: rounded, embedded Lexend, pill hover rows, hand-drawn accent checkmark, SmoothScroller,
    // keyboard and a 100 ms fade. Besides plain rows it holds toggles, steppers, sliders and colour swatches, and
    // SetItems swaps pages in place (Subtitles -> Style -> Font) without the popup jumping around.
    sealed class PopupMenu : Form, IBlendPopup
    {
        static PopupMenu current;
        static IBlendPopup currentAny;
        static Control lastClosedOwner;
        static string lastClosedTrigger;
        static long lastClosedMs = long.MinValue / 2, anyClosedMs = long.MinValue / 2;
        static readonly Stopwatch popupClock = Stopwatch.StartNew();

        float s;
        List<PopupItem> items = new List<PopupItem>();
        Font fItem, fSel, fSmall, fIcon;
        readonly SmoothScroller sc;
        readonly int maxVisibleRows, minWidth;
        int maxHeight;
        Control ownerCtrl;
        string triggerId;
        Rectangle anchor;                      // screen rect the popup hangs from
        Point restLoc;
        bool opensAbove;
        const int SlidePx = 11;
        readonly PopupChrome chrome = new PopupChrome();

        /// <summary>Open upward whenever there is room, as the player's bottom bar needs.</summary>
        public bool PreferAbove;
        /// <summary>When true, opens as a child context menu without closing the parent popup.</summary>
        public bool SubPopup;
        /// <summary>Fired immediately when CloseMenu begins (before any close fade-out finishes).</summary>
        public event Action MenuClosing;
        int hover = -1, keyIdx = -1, dragRow = -1;
        string hotPart;                        // "minus" / "plus" / "reset" / "c3" inside the hovered row
        bool closing, allowDeactivateClose = true;
        readonly Dictionary<PopupItem, float> toggleT = new Dictionary<PopupItem, float>();
        float hoverPillY, hoverPillH, hoverAlpha;

        int S(float v) => (int)Math.Round(v * s);
        int Pad => S(5);
        int ContentH => Pad * 2 + items.Sum(RowHeight);
        bool Scrollable => ContentH > Height;

        public PopupMenu(float scale, IEnumerable<PopupItem> entries, int maxVisibleRows = 9, int minWidthPx = 0)
        {
            s = scale;
            this.maxVisibleRows = maxVisibleRows;
            maxHeight = Pad * 2 + maxVisibleRows * S(28);
            minWidth = minWidthPx;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            BuildFonts();

            sc = new SmoothScroller(this, () => ContentH - Height) { S = v => S(v) };
            BackColor = Theme.Bg;
            Load_(entries, true);
        }

        void BuildFonts()
        {
            var oItem = fItem; var oSel = fSel; var oSmall = fSmall; var oIcon = fIcon;
            fItem = Theme.Ui(9.0f, s);
            fSel = Theme.UiSemi(9.0f, s);
            fSmall = Theme.Ui(8.25f, s);
            fIcon = Theme.Icons(8f, s);
            oItem?.Dispose(); oSel?.Dispose(); oSmall?.Dispose(); oIcon?.Dispose();
        }

        public float ScaleForTest => s;

        public void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            maxHeight = Pad * 2 + maxVisibleRows * S(28);
            BuildFonts();
            Load_(items, true);
        }

        // swap the rows (a sub page, or back). keepScroll: the same page rebuilt
        public void SetItems(IEnumerable<PopupItem> entries, bool keepScroll = false)
        {
            int at = sc.Value, content = ContentH, height = Height;
            var key = keyIdx >= 0 && keyIdx < items.Count ? items[keyIdx] : null;
            Load_(entries, !keepScroll);
            if (keepScroll)
            {
                // the rows keep their distance from the bottom edge when one comes or goes above them
                sc.JumpTo(at + (ContentH - content) - (Height - height));
                if (key != null) keyIdx = items.FindIndex(x => x.Kind == key.Kind && x.Text == key.Text);
            }
            Place();
            Invalidate();
        }

        void Load_(IEnumerable<PopupItem> entries, bool toSelection)
        {
            items = entries != null ? entries.Where(x => x != null).ToList() : new List<PopupItem>();
            hover = dragRow = -1;
            hotPart = null;
            Motion.Cancel(this, "ha");
            hoverAlpha = 0f;
            int widest = S(64);
            foreach (var it in items)
            {
                if (it.Kind == PopupKind.Note || it.Kind == PopupKind.Separator) continue;
                int w = Measure(it.Text, it.Selected ? fSel : fItem);
                if (!string.IsNullOrEmpty(it.Detail)) w += Measure(it.Detail, fSmall) + S(14);
                if (it.Kind == PopupKind.Toggle) w += S(40);
                if (w > widest) widest = w;
            }
            int width = Math.Max(minWidth, widest + S(44));
            int content = Pad * 2 + items.Sum(i => RowHeight(i, width));
            ClientSize = new Size(width, Math.Max(Pad * 2 + S(28), Math.Min(content, maxHeight)));
            keyIdx = items.FindIndex(x => x.Selected && x.Focusable);
            sc.JumpTo(0);
            if (toSelection && keyIdx >= 0 && content > Height) sc.JumpTo(RowTop(keyIdx) - (Height - RowHeight(items[keyIdx])) / 2);
        }

        int Measure(string text, Font f) => TextRenderer.MeasureText(text ?? "", f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

        int RowHeight(PopupItem it) => RowHeight(it, Width);

        int RowHeight(PopupItem it, int width)
        {
            switch (it.Kind)
            {
                case PopupKind.Header: return S(24);
                case PopupKind.Back: return S(30);
                case PopupKind.Separator: return S(9);
                case PopupKind.Toggle: return S(30);
                case PopupKind.Stepper: return S(62);
                case PopupKind.Slider: return S(44);
                case PopupKind.Swatches: return S(54);
                case PopupKind.Note:
                    return TextRenderer.MeasureText(it.Text ?? "", fSmall, new Size(Math.Max(S(80), width - Pad * 2 - S(20)), int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(6);
                default: return S(28);
            }
        }

        int RowTop(int idx)
        {
            int y = Pad;
            for (int i = 0; i < idx; i++) y += RowHeight(items[i]);
            return y;
        }

        // the row's rectangle on screen right now
        Rectangle RowRect(int idx) => new Rectangle(Pad, RowTop(idx) - sc.Value, Width - Pad * 2 - (Scrollable ? S(8) : 0), RowHeight(items[idx]));

        // ---------------------------------------------------------------- open / close
        public static bool IsOpen => (current != null && !current.closing && !current.IsDisposed) || (currentAny != null && !currentAny.IsClosingOrDisposed);
        public static PopupMenu Current => current != null && !current.closing && !current.IsDisposed ? current : null;
        public static IBlendPopup CurrentAny => IsOpen ? (currentAny ?? Current) : null;
        public static bool JustClosed(int ms = 280) => popupClock.ElapsedMilliseconds - anyClosedMs < ms;

        Control IBlendPopup.OwnerCtrl => ownerCtrl;
        string IBlendPopup.TriggerId => triggerId;
        bool IBlendPopup.IsClosingOrDisposed => closing || IsDisposed;
        void IBlendPopup.ClosePopup() => CloseMenu();

        public static void RegisterOpen(IBlendPopup p) { CloseCurrent(); currentAny = p; lastClosedOwner = null; lastClosedTrigger = null; }
        public static void NotifyClosed(IBlendPopup p, Control owner, string trigger)
        {
            if (currentAny == p) currentAny = null;
            anyClosedMs = popupClock.ElapsedMilliseconds;
            if (owner != null && !string.IsNullOrEmpty(trigger))
            {
                lastClosedOwner = owner;
                lastClosedTrigger = trigger;
                lastClosedMs = popupClock.ElapsedMilliseconds;
            }
        }

        public static void CloseCurrent()
        {
            if (current != null && !current.IsDisposed) current.CloseMenu();
            if (currentAny != null && !currentAny.IsClosingOrDisposed) currentAny.ClosePopup();
        }

        // a press somewhere on a bar: close the popup unless this is its own button (the click then toggles it)
        public static void CloseUnless(Control owner, string trigger)
        {
            var act = CurrentAny;
            if (act != null && (act.OwnerCtrl != owner || act.TriggerId != trigger)) act.ClosePopup();
        }

        public static bool ShouldSwallowTrigger(Control owner, string trigger, long? nowMs = null, int windowMs = 280)
        {
            if (string.IsNullOrEmpty(trigger)) return false;
            var act = CurrentAny;
            if (act != null && !act.IsClosingOrDisposed && act.OwnerCtrl == owner &&
                string.Equals(act.TriggerId, trigger, StringComparison.Ordinal))
            {
                act.ClosePopup();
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
        public int HoverIndexForTest
        {
            get => hover;
            set
            {
                hover = value;
                if (hover >= 0 && hover < items.Count)
                {
                    var rr = RowRect(hover);
                    hoverPillY = rr.Y + sc.Value;
                    hoverPillH = rr.Height;
                    hoverAlpha = 1f;
                }
                else hoverAlpha = 0f;
                Invalidate();
            }
        }
        public int KeyIndexForTest => keyIdx;
        public void HoverRowForTest(int idx) { hover = idx; if (idx >= 0) keyIdx = idx; AnimateHoverPill(idx); Invalidate(); }
        public float HoverPillYForTest => hoverPillY;
        public float HoverPillAlphaForTest => hoverAlpha;
        public int RowTopForTest(int idx) => RowTop(idx);
        public SmoothScroller ScrollerForTest => sc;
        public int ScrollValueForTest => sc.Value;
        public Rectangle RowRectForTest(int idx) => RowRect(idx);

        public void DisableAutoCloseForTest() { allowDeactivateClose = false; }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW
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
            SyncChrome();            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = null)
        {
            if (!SubPopup)
            {
                CloseCurrent();
                current = this;
                currentAny = this;
                lastClosedOwner = null;
                lastClosedTrigger = null;
            }
            ownerCtrl = owner;
            triggerId = trigger;
            anchor = owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient;
            SetScale(Dpi.ForRect(anchor));
            var wa = Screen.FromRectangle(anchor).WorkingArea;
            int gap = S(5);
            opensAbove = PreferAbove && anchor.Top - gap - Height >= wa.Top + gap
                || anchor.Bottom + gap + Height > wa.Bottom - gap || anchor.Top > wa.Top + wa.Height / 2;
            Place();
            // owned by the window it came from (the main window for the floating bars), so closing hands focus back there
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
            int gap = S(5);
            int x = Math.Max(wa.Left + gap, Math.Min(anchor.Left, wa.Right - Width - gap));
            int y = opensAbove ? anchor.Top - gap - Height : anchor.Bottom + gap;
            y = Math.Max(wa.Top + gap, Math.Min(y, wa.Bottom - Height - gap));
            restLoc = new Point(x, y);
            Location = restLoc;
        }

        public void ShowForTest(int hoverIndex = -1)
        {
            allowDeactivateClose = false;
            HoverIndexForTest = hoverIndex;
            Motion.Cancel(this, "pop");
            Opacity = 1;
            Show();
        }

        public void CloseMenu()
        {
            if (closing || IsDisposed) return;
            closing = true;
            if (!SubPopup)
            {
                if (current == this) current = null;
                NotifyClosed(this, ownerCtrl, triggerId);
            }
            MenuClosing?.Invoke();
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

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (allowDeactivateClose && !closing && IsHandleCreated)
                BeginInvoke((Action)(() => CloseMenu()));
        }

        // ---------------------------------------------------------------- actions
        int ItemAt(Point p)
        {
            if (Scrollable && p.X >= Width - S(12)) return -1;
            if (p.X < Pad || p.X >= Width - Pad) return -1;
            int y = Pad - sc.Value;
            for (int i = 0; i < items.Count; i++)
            {
                int h = RowHeight(items[i]);
                if (p.Y >= y && p.Y < y + h) return items[i].Focusable ? i : -1;
                y += h;
            }
            return -1;
        }

        Rectangle MinusRect(Rectangle r) => new Rectangle(r.X + S(10), r.Y + S(30), (r.Width - S(28)) / 2, S(28));
        Rectangle PlusRect(Rectangle r) { var m = MinusRect(r); return new Rectangle(m.Right + S(8), m.Y, m.Width, m.Height); }
        Rectangle ResetRect(Rectangle r) => new Rectangle(r.Right - S(60), r.Y + S(3), S(50), S(22));
        Rectangle TrackRect(Rectangle r) => new Rectangle(r.X + S(10), r.Y + S(28), r.Width - S(20), S(16));
        Rectangle SwatchRect(Rectangle r, int i, int count)
        {
            int d = S(22), gap = count > 1 ? Math.Min(S(12), (r.Width - S(20) - count * d) / (count - 1)) : 0;
            return new Rectangle(r.X + S(10) + i * (d + gap), r.Y + S(28), d, d);
        }

        string PartAt(int idx, Point p)
        {
            if (idx < 0) return null;
            var it = items[idx];
            var r = RowRect(idx);
            if (it.Kind == PopupKind.Stepper)
            {
                if (MinusRect(r).Contains(p)) return "minus";
                if (PlusRect(r).Contains(p)) return "plus";
                if (it.Reset != null && (it.CanReset?.Invoke() ?? true) && ResetRect(r).Contains(p)) return "reset";
            }
            if (it.Kind == PopupKind.Swatches)
                for (int i = 0; i < it.Colors.Length; i++)
                    if (Rectangle.Inflate(SwatchRect(r, i, it.Colors.Length), S(4), S(4)).Contains(p)) return "c" + i;
            return null;
        }

        void EnsureVisible(int idx)
        {
            if (idx < 0 || idx >= items.Count) return;
            int top = RowTop(idx), bot = top + RowHeight(items[idx]);
            if (top - sc.Value < Pad) sc.JumpTo(top - Pad);
            else if (bot - sc.Value > Height - Pad) sc.JumpTo(bot - (Height - Pad));
        }

        void ActivateItem(int idx)
        {
            if (idx < 0 || idx >= items.Count) return;
            var it = items[idx];
            var act = it.Click;
            switch (it.Kind)
            {
                case PopupKind.Item:
                    if (!it.KeepOpen) CloseMenu();
                    act?.Invoke();
                    break;
                case PopupKind.Link:
                case PopupKind.Back:
                case PopupKind.Toggle:
                    act?.Invoke();
                    break;
            }
            if (!closing && !IsDisposed) Invalidate();
        }

        // run a row's action (the tests press rows this way)
        public void ActivateForTest(int idx) => ActivateItem(idx);

        void Adjust(PopupItem it, int dir)
        {
            if (it.Kind == PopupKind.Stepper) (dir < 0 ? it.Minus : it.Plus)?.Invoke();
            else if (it.Kind == PopupKind.Slider) SetSlider(it, it.Number() + dir * it.Step);
            else if (it.Kind == PopupKind.Swatches)
            {
                int i = Array.FindIndex(it.Colors, c => c.ToArgb() == it.Picked().ToArgb());
                it.Pick(it.Colors[Math.Max(0, Math.Min(it.Colors.Length - 1, i + dir))]);
            }
            Invalidate();
        }

        void SetSlider(PopupItem it, double v)
        {
            v = Math.Round(v / it.Step) * it.Step;
            v = Math.Max(it.Min, Math.Min(it.Max, v));
            if (Math.Abs(v - it.Number()) > 1e-9) it.SetNumber(v);
            Invalidate();
        }

        void DragSlider(int x)
        {
            var it = items[dragRow];
            var t = TrackRect(RowRect(dragRow));
            double f = Math.Max(0, Math.Min(1, (x - t.X - S(6)) / (double)Math.Max(1, t.Width - S(12))));
            SetSlider(it, it.Min + f * (it.Max - it.Min));
        }

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);

            float rad = S(10);
            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.Fill(g, surface, Theme.MenuBack, rad);
            Theme.FillGradient(g, surface, Color.FromArgb(236, Theme.GlassTop), Color.FromArgb(236, Theme.GlassBottom), rad);

            int active = hover >= 0 ? hover : keyIdx;
            if (Scrollable) g.SetClip(new Rectangle(0, Pad, Width, Height - Pad * 2));
            // Smoothly following hover/focus highlight pill behind list rows
            if (hoverAlpha > 0.01f && hoverPillH > 1f)
            {
                var pillR = new RectangleF(Pad, hoverPillY - sc.Value, Width - Pad * 2 - (Scrollable ? S(8) : 0), hoverPillH);
                int a = (int)Math.Round(255 * hoverAlpha);
                Theme.Fill(g, pillR, Color.FromArgb((int)Math.Round(a * 0.88), Theme.MenuHi), S(6));
                Surface.DrawSpecularRim(g, pillR, S(6), Color.FromArgb((int)Math.Round(48 * hoverAlpha), 255, 255, 255), Color.FromArgb((int)Math.Round(10 * hoverAlpha), 255, 255, 255), Math.Max(1f, 0.9f * s));
            }
            for (int i = 0; i < items.Count; i++)
            {
                var rr = RowRect(i);
                if (rr.Bottom < 0 || rr.Top > Height) continue;
                DrawRow(g, items[i], rr, i == active, i == hover);
            }

            if (Scrollable)
            {
                sc.DrawBar(g);
                g.ResetClip();
            }

            Surface.DrawSpecularRim(g, surface, rad, Theme.GlassRimTop, Theme.GlassRimBottom, Math.Max(1f, s));
        }

        void DrawRow(Graphics g, PopupItem it, Rectangle rr, bool active, bool hovered)
        {
            // the check mark gets a column only on pages that have a picked row
            var text = Rectangle.FromLTRB(rr.X + (it.Kind == PopupKind.Back || items.Any(x => x.Selected) ? S(24) : S(8)), rr.Y, rr.Right - S(8), rr.Bottom);
            var head = new Rectangle(rr.X + S(8), rr.Y + S(2), rr.Width - S(16), S(22));
            switch (it.Kind)
            {
                case PopupKind.Header:
                    TextRenderer.DrawText(g, it.Text ?? "", fSel, new Rectangle(rr.X + S(10), rr.Y, rr.Width - S(20), rr.Height), Theme.Dim, Ux.L);
                    return;
                case PopupKind.Separator:
                    g.SmoothingMode = SmoothingMode.None;
                    using (var pen = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border)) g.DrawLine(pen, rr.X + S(8), rr.Y + rr.Height / 2, rr.Right - S(8), rr.Y + rr.Height / 2);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    return;
                case PopupKind.Note:
                    TextRenderer.DrawText(g, it.Text ?? "", fSmall, new Rectangle(rr.X + S(10), rr.Y + S(2), rr.Width - S(20), rr.Height), Theme.Dim,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    return;
                case PopupKind.Back:
                    if (active && hoverAlpha <= 0.01f) Theme.Fill(g, rr, Theme.MenuHi, S(6));
                    Theme.Glyph(g, Theme.GBack, fIcon, new Rectangle(rr.X + S(4), rr.Y, S(20), rr.Height), Theme.Sub);
                    TextRenderer.DrawText(g, it.Text ?? "", fSel, text, Theme.Text, Ux.L);
                    return;
                case PopupKind.Toggle:
                    if (active && hoverAlpha <= 0.01f) Theme.Fill(g, rr, Theme.MenuHi, S(6));
                    TextRenderer.DrawText(g, it.Text ?? "", fItem, new Rectangle(rr.X + S(10), rr.Y, rr.Width - S(60), rr.Height), Theme.Text, Ux.L);
                    Pill(g, new RectangleF(rr.Right - S(46), rr.Y + (rr.Height - S(18)) / 2f, S(36), S(18)), it, it.On());
                    return;
                case PopupKind.Stepper:
                    {
                        if (active && !hovered) Theme.Stroke(g, rr, Theme.MenuHi, S(8), Math.Max(1, s));
                        TextRenderer.DrawText(g, it.Text ?? "", fItem, head, Theme.Text, Ux.L);
                        bool canReset = it.Reset != null && (it.CanReset?.Invoke() ?? true);
                        var val = new Rectangle(head.X, head.Y, head.Width - (it.Reset != null ? S(56) : 0), head.Height);
                        TextRenderer.DrawText(g, it.Value?.Invoke() ?? "", fSel, val, canReset ? Theme.Accent : Theme.Sub, Ux.R);
                        if (it.Reset != null)
                        {
                            var rs = ResetRect(rr);
                            if (hovered && hotPart == "reset") Theme.Fill(g, rs, Theme.MenuHi, rs.Height / 2f);
                            TextRenderer.DrawText(g, "Reset", fSmall, rs, canReset ? Theme.Sub : Theme.Dim, Ux.C);
                        }
                        StepButton(g, MinusRect(rr), it.MinusText, hovered && hotPart == "minus");
                        StepButton(g, PlusRect(rr), it.PlusText, hovered && hotPart == "plus");
                        return;
                    }
                case PopupKind.Slider:
                    {
                        if (active) Theme.Fill(g, rr, Theme.MenuHi, S(8));
                        TextRenderer.DrawText(g, it.Text ?? "", fItem, head, Theme.Text, Ux.L);
                        TextRenderer.DrawText(g, it.Value?.Invoke() ?? "", fSel, head, Theme.Sub, Ux.R);
                        var t = TrackRect(rr);
                        var line = new RectangleF(t.X + S(6), t.Y + t.Height / 2f - S(2), t.Width - S(12), S(4));
                        float f = (float)Math.Max(0, Math.Min(1, (it.Number() - it.Min) / Math.Max(1e-9, it.Max - it.Min)));
                        Theme.Fill(g, line, Theme.Track, line.Height / 2);
                        if (f > 0) Theme.FillAccent(g, new RectangleF(line.X, line.Y, Math.Max(line.Height, line.Width * f), line.Height), line.Height / 2, topHighlight: false);
                        var knobCenter = new PointF(line.X + line.Width * f, line.Y + line.Height / 2);
                        if (active) Theme.Disc(g, knobCenter, S(8.5f), Color.FromArgb(52, Theme.Accent));
                        Theme.Disc(g, knobCenter, S(6), Theme.Text);
                        return;
                    }
                case PopupKind.Swatches:
                    {
                        if (active && !hovered) Theme.Stroke(g, rr, Theme.MenuHi, S(8), Math.Max(1, s));
                        TextRenderer.DrawText(g, it.Text ?? "", fItem, head, Theme.Text, Ux.L);
                        int picked = it.Picked().ToArgb();
                        for (int c = 0; c < it.Colors.Length; c++)
                        {
                            var sw = SwatchRect(rr, c, it.Colors.Length);
                            var mid = new PointF(sw.X + sw.Width / 2f, sw.Y + sw.Height / 2f);
                            bool sel = it.Colors[c].ToArgb() == picked;
                            if (sel) Theme.Disc(g, mid, sw.Width / 2f + S(3), Theme.Accent);
                            if (sel) Theme.Disc(g, mid, sw.Width / 2f + S(1), Theme.MenuBack);
                            Theme.Disc(g, mid, sw.Width / 2f - (sel ? S(1) : hovered && hotPart == "c" + c ? 0 : S(2)), it.Colors[c]);
                        }
                        return;
                    }
            }
            if (active && hoverAlpha <= 0.01f)
            {
                Theme.Fill(g, rr, Theme.MenuHi, S(6));
                Theme.DrawTopHighlight(g, rr, S(6));
            }
            else if (it.Selected && !active)
            {
                Theme.FillGradient(g, rr, Color.FromArgb(28, Theme.Accent), Color.FromArgb(14, Theme.Accent), S(6));
                Theme.DrawTopHighlight(g, rr, S(6));
            }
            if (it.Selected)
            {
                float cx = rr.X + S(12), cy = rr.Y + rr.Height / 2f;
                using (var pen = new Pen(Theme.Accent, Math.Max(1.6f, s * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(cx - S(4.2f), cy + S(0.4f)), new PointF(cx - S(1.2f), cy + S(3.3f)), new PointF(cx + S(4.4f), cy - S(3.0f)) });
            }
            if (it.Kind == PopupKind.Link)
            {
                Theme.Glyph(g, Theme.GChevron, fIcon, new Rectangle(rr.Right - S(20), rr.Y, S(16), rr.Height), Theme.Dim);
                text.Width -= S(14);
            }
            if (!string.IsNullOrEmpty(it.Detail))
            {
                int dw = Math.Min(text.Width / 2 + S(30), Measure(it.Detail, fSmall) + S(2));
                TextRenderer.DrawText(g, it.Detail, fSmall, new Rectangle(text.Right - dw, text.Y, dw, text.Height), Theme.Dim, Ux.R);
                text.Width -= dw + S(6);
            }
            TextRenderer.DrawText(g, it.Text ?? "", it.Selected ? fSel : fItem, text, it.Disabled ? Theme.Dim : it.Selected ? Theme.Accent : Theme.Text, Ux.L);
        }

        void StepButton(Graphics g, Rectangle r, string text, bool hot)
        {
            Theme.Fill(g, r, hot ? Theme.CardHover : Theme.Card, S(8));
            Theme.DrawTopHighlight(g, r, S(8));
            if (Theme.Hairline != Color.Empty) Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, S(8), Math.Max(1, s));
            TextRenderer.DrawText(g, text ?? "", fSel, r, Theme.Text, Ux.C);
        }

        void Pill(Graphics g, RectangleF pill, PopupItem item, bool on)
        {
            float target = on ? 1f : 0f;
            if (!toggleT.TryGetValue(item, out float t))
            {
                t = target;
                toggleT[item] = t;
            }
            else if (Math.Abs(t - target) > 0.001f)
            {
                Motion.To(this, "tog:" + item.GetHashCode(), t, target, Motion.PopupMs, v => { toggleT[item] = v; Invalidate(); }, Motion.EaseInOut);
                t = toggleT[item];
            }

            float rad = pill.Height / 2f;
            if (t < 0.999f) Theme.Stroke(g, pill, Theme.Sub, rad, Math.Max(1, s));
            if (t > 0.001f)
            {
                if (t >= 0.999f) Theme.FillAccent(g, pill, rad, topHighlight: true);
                else
                {
                    Theme.FillGradient(g, pill, Color.FromArgb((int)Math.Round(255 * t), Theme.AccentTop), Color.FromArgb((int)Math.Round(255 * t), Theme.AccentBottom), rad);
                }
            }
            float d = Motion.Lerp(S(10), S(12), t);
            float kx = Motion.Lerp(pill.X + S(4), pill.Right - S(3) - d, t);
            g.FillEllipse(Theme.Brush(Motion.Lerp(Theme.Sub, Theme.Ink, t)), kx, pill.Y + (pill.Height - d) / 2f, d, d);
        }

        // ---------------------------------------------------------------- input
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (sc.MouseDown(e)) return;
            int idx = ItemAt(e.Location);
            if (e.Button == MouseButtons.Left && idx >= 0 && items[idx].Kind == PopupKind.Slider)
            {
                dragRow = keyIdx = idx;
                Capture = true;
                DragSlider(e.X);
            }
        }

        void AnimateHoverPill(int idx)
        {
            if (idx >= 0 && idx < items.Count && items[idx].Kind != PopupKind.Stepper && items[idx].Kind != PopupKind.Swatches)
            {
                float targetY = RowTop(idx);
                float targetH = RowHeight(items[idx]);
                if (hoverAlpha < 0.05f)
                {
                    hoverPillY = targetY;
                    hoverPillH = targetH;
                }
                else
                {
                    Motion.SpringTo(this, "hy", hoverPillY, targetY, v => { hoverPillY = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.82f, epsilon: 0.2f, allowHidden: true);
                    Motion.SpringTo(this, "hh", hoverPillH, targetH, v => { hoverPillH = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.9f, epsilon: 0.2f, allowHidden: true);
                }
                Motion.To(this, "ha", hoverAlpha, 1f, Motion.HoverMs, v => { hoverAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
            }
            else
            {
                Motion.To(this, "ha", hoverAlpha, 0f, Motion.HoverMs, v => { hoverAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragRow >= 0) { DragSlider(e.X); return; }
            if (sc.MouseMove(e)) { if (hover != -1) { hover = -1; AnimateHoverPill(-1); Invalidate(); } Cursor = Cursors.Default; return; }
            int h = ItemAt(e.Location);
            string part = PartAt(h, e.Location);
            if (h != hover || part != hotPart)
            {
                hover = h;
                hotPart = part;
                if (h >= 0) keyIdx = h;
                AnimateHoverPill(h);
                bool clickable = h >= 0 && (part != null || (items[h].Kind != PopupKind.Stepper && items[h].Kind != PopupKind.Swatches));
                Cursor = clickable ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragRow >= 0) { dragRow = -1; Capture = false; return; }
            if (sc.MouseUp(e)) return;
            if (e.Button != MouseButtons.Left) return;
            int idx = ItemAt(e.Location);
            if (idx < 0) return;
            var it = items[idx];
            if (it.Kind == PopupKind.Stepper || it.Kind == PopupKind.Swatches)
            {
                string part = PartAt(idx, e.Location);
                if (part == "minus") it.Minus?.Invoke();
                else if (part == "plus") it.Plus?.Invoke();
                else if (part == "reset") it.Reset?.Invoke();
                else if (part != null) it.Pick(it.Colors[int.Parse(part.Substring(1))]);
                Invalidate();
                return;
            }
            ActivateItem(idx);
        }

        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); if (!Capture) dragRow = -1; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != -1) { hover = -1; hotPart = null; Cursor = Cursors.Default; AnimateHoverPill(-1); Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Wheel(e.Delta); }

        // also for a wheel notch Windows gave the main window while the cursor was over this popup
        public void Wheel(int delta) => sc.Wheel(delta, S(64));

        protected override bool IsInputKey(Keys k) =>
            k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Home || k == Keys.End || base.IsInputKey(k);

        void MoveKey(int from, int dir)
        {
            for (int i = from; i >= 0 && i < items.Count; i += dir)
                if (items[i].Focusable) { hover = -1; keyIdx = i; EnsureVisible(i); AnimateHoverPill(i); Invalidate(); return; }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var back = items.FirstOrDefault(x => x.Kind == PopupKind.Back);
            if (e.KeyCode == Keys.Escape) { if (back != null) back.Click?.Invoke(); else CloseMenu(); e.Handled = true; return; }
            if (items.Count == 0) return;
            int sel = hover >= 0 ? hover : keyIdx;
            if (e.KeyCode == Keys.Down) { MoveKey(keyIdx < 0 ? 0 : keyIdx + 1, 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { MoveKey(keyIdx <= 0 ? 0 : keyIdx - 1, keyIdx <= 0 ? 1 : -1); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { MoveKey(0, 1); e.Handled = true; }
            else if (e.KeyCode == Keys.End) { MoveKey(items.Count - 1, -1); e.Handled = true; }
            else if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) && sel >= 0)
            {
                var it = items[sel];
                if (it.Kind == PopupKind.Stepper || it.Kind == PopupKind.Slider || it.Kind == PopupKind.Swatches) Adjust(it, e.KeyCode == Keys.Left ? -1 : 1);
                else if (e.KeyCode == Keys.Left) back?.Click?.Invoke();
                else if (it.Kind == PopupKind.Link) ActivateItem(sel);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                if (sel >= 0) ActivateItem(sel);
                e.Handled = true;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                if (current == this) current = null;
                if (currentAny == this) currentAny = null;
                sc.Dispose();
                chrome.Dispose();
                fItem.Dispose();
                fSel.Dispose();
                fSmall.Dispose();
                fIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
