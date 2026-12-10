using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Copied from Minibar Controls.cs (Toggle, FlatBtn, SmoothScroller), trimmed to Dark / OLED.
namespace Blend
{
    static class Ux
    {
        public const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
        public const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
        public const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
    }

    abstract class MbControl : Control
    {
        protected float s;
        protected MbControl(float scale)
        {
            s = scale;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected int S(float v) => (int)Math.Round(v * s);
        public virtual void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            OnScaleChanged();
            Invalidate();
        }
        protected virtual void OnScaleChanged() { }
    }

    class Toggle : MbControl
    {
        bool on;
        float onT, hoverT, pressT, focusT;
        Font ownedFont, ownedHintFont;
        public event Action Changed;
        public string Hint = null;
        public Toggle(string text, float scale) : base(scale)
        {
            Text = text;
            BuildFonts();
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Height = S(28);
        }
        void BuildFonts()
        {
            var oldF = ownedFont;
            var oldH = ownedHintFont;
            ownedFont = Theme.Ui(10f, s);
            ownedHintFont = Theme.Ui(8.75f, s);
            Font = ownedFont;
            oldF?.Dispose();
            oldH?.Dispose();
        }
        protected override void OnScaleChanged()
        {
            BuildFonts();
            Height = S(28);
        }
        public bool On
        {
            get => on;
            set
            {
                if (on == value) return;
                on = value;
                Motion.SpringTo(this, "on", onT, on ? 1f : 0f, v => { onT = v; Invalidate(); }, naturalFreq: 30f, dampingRatio: 0.85f);
            }
        }
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Motion.To(this, "hover", hoverT, 1f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Motion.To(this, "hover", hoverT, 0f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 42f, dampingRatio: 0.88f);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled)
                Motion.SpringTo(this, "press", pressT, 1f, v => { pressT = v; Invalidate(); }, naturalFreq: 44f, dampingRatio: 0.88f);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 40f, dampingRatio: 0.84f);
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); if (!Enabled) return; On = !On; Changed?.Invoke(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { On = !On; Changed?.Invoke(); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Motion.To(this, "focus", focusT, 1f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Motion.To(this, "focus", focusT, 0f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int top = Hint != null ? S(2) : (Height - S(20)) / 2;
            var pill = new RectangleF(S(1), top, S(40), S(20));
            Surface.DrawTogglePill(g, pill, onT, hoverT, pressT, focusT, Enabled, s);

            var tr = new Rectangle(S(52), (int)pill.Y - S(2), Width - S(52), S(24));
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? ForeColor : Theme.Dim, Ux.L);
            if (Hint != null)
                TextRenderer.DrawText(g, Hint, ownedHintFont, new Rectangle(S(52), tr.Bottom, Width - S(52), Height - tr.Bottom), Theme.Dim,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); ownedFont?.Dispose(); ownedHintFont?.Dispose(); ownedFont = ownedHintFont = null; }
            base.Dispose(disposing);
        }
    }

    class FlatBtn : MbControl
    {
        public bool Primary;
        float hoverT, pressT, focusT;
        Font ownedFont;
        public FlatBtn(string text, float scale, bool primary = false) : base(scale)
        {
            Text = text;
            Primary = primary;
            BuildFont();
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Size = new Size(S(120), S(32));
        }
        void BuildFont()
        {
            var old = ownedFont;
            ownedFont = Primary ? Theme.UiSemi(10f, s) : Theme.Ui(10f, s);
            Font = ownedFont;
            old?.Dispose();
        }
        protected override void OnScaleChanged() => BuildFont();
        public void FitWidth(int minWidth = 82, int padX = 28)
        {
            int tw = TextRenderer.MeasureText(Text ?? "", Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            Size = new Size(Math.Max(S(minWidth), tw + S(padX)), S(34));
        }
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Motion.To(this, "hover", hoverT, 1f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Motion.To(this, "hover", hoverT, 0f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 42f, dampingRatio: 0.88f);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled)
                Motion.SpringTo(this, "press", pressT, 1f, v => { pressT = v; Invalidate(); }, naturalFreq: 46f, dampingRatio: 0.88f);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 38f, dampingRatio: 0.82f);
        }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty); }
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Motion.To(this, "focus", focusT, 1f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Motion.To(this, "focus", focusT, 0f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            float settleY = Enabled ? Motion.Clamp01(pressT) * Math.Max(1f, 1f * s) : 0f;
            float bh = Math.Max(2f, Height - 1.5f - Math.Max(1f, 1f * s));
            var body = new RectangleF(0.5f, 0.5f + settleY, Math.Max(2f, Width - 1.5f), bh);
            float rad = S(7.5f);
            Color fg;
            if (!Enabled)
            {
                fg = Theme.Dim;
                Theme.Fill(g, body, Theme.CardSoft, rad);
                Color edge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, body, edge, rad, Math.Max(1, s));
            }
            else if (Primary)
            {
                fg = Theme.Ink;
                Surface.DrawPrimaryAccent(g, body, rad, hoverT, pressT, s, specularRim: true);
                if (focusT > 0.01f)
                    Theme.Stroke(g, body, Color.FromArgb((int)Math.Round(220 * Motion.Clamp01(focusT)), Theme.Text), rad, Math.Max(1, s));
            }
            else
            {
                fg = Theme.Text;
                Surface.DrawElevatedCard(g, body, rad, s, hoverT, pressT, focusT);
            }
            var textRect = new Rectangle(0, (int)Math.Round(settleY), Width, (int)Math.Round(bh) + 1);
            TextRenderer.DrawText(g, Text, Font, textRect, fg, Ux.C);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); ownedFont?.Dispose(); ownedFont = null; }
            base.Dispose(disposing);
        }
    }
    // Momentum scrolling for the owner-drawn lists: the wheel moves a target and a critically damped spring carries
    // the view there, keeping its speed when another notch arrives (no restarts or jolts). Touchpad pixel deltas
    // follow 1:1. The scroll bar is a slim rounded overlay: it fades in on scroll or hover and fades away after a
    // short rest. Its only idle cost is one one-shot timer that stops as soon as the bar has faded out.
    sealed class SmoothScroller : IDisposable
    {
        readonly Control owner;
        readonly Timer fadeTimer = new Timer { Interval = 900 };
        readonly Func<int> max;
        float pos, target;
        float barAlpha;

        public SmoothScroller(Control c, Func<int> maxScroll)
        {
            owner = c;
            max = maxScroll;
            fadeTimer.Tick += (o, e) => FadeTick();
        }

        public int Value => (int)Math.Round(pos);
        public float BarAlpha => barAlpha;
        public bool FadeTimerRunning => fadeTimer.Enabled;
        public int IdleDelayMs { get { return fadeTimer.Interval; } set { fadeTimer.Interval = Math.Max(10, value); } }
        public void RevealBar() => Reveal();

        float Clamp(float v) => Math.Max(0, Math.Min(Math.Max(0, max()), v));

        void Repaint() { if (!owner.IsDisposed) owner.Invalidate(); }

        public void Wheel(int delta, float pixelsPerNotch)
        {
            float step = delta * pixelsPerNotch / 120f;
            if (Math.Abs(delta) < 120 || !Motion.AnimationsEnabled)
            {
                // touchpad or reduced motion: follow 1:1 with no glide
                Motion.Cancel(this, "scroll");
                target = pos = Clamp(pos - step);
                Reveal();
                owner.Invalidate();
                owner.Update();
                return;
            }
            target = Clamp(target - step);
            Reveal();
            Motion.SpringTo(this, "scroll", pos, target, v =>
            {
                pos = v;
                if (!owner.IsDisposed) { owner.Invalidate(); owner.Update(); }
            }, naturalFreq: 22f, dampingRatio: 1f, epsilon: 0.25f, allowHidden: true);
        }

        // ---- scroll bar: drawn by the owner via DrawBar, dragged or clicked through the Mouse* calls
        public Func<float, int> S = v => (int)Math.Round(v);
        public Func<int> TopInset = () => 0;
        public Func<int> BottomInset = () => 0;     // a footer under the list that the bar stays out of
        bool drag, barHover;
        float barHoverT;
        int grab;
        public bool Dragging => drag;
        int BarTop => Math.Max(0, TopInset());
        int BarH => Math.Max(1, owner.Height - BarTop - Math.Max(0, BottomInset()));
        int ContentH => Math.Max(0, max()) + BarH;
        bool HasBar => max() > 0;
        Rectangle Zone => new Rectangle(owner.Width - S(12), BarTop, S(12), BarH);

        void AnimateBarHover(bool big)
        {
            Motion.To(this, "bar", barHoverT, big ? 1f : 0f, Motion.HoverMs, v =>
            {
                barHoverT = v;
                Repaint();
            }, Motion.EaseOut, allowHidden: true);
        }

        // show the bar and (re)start the rest timer
        void Reveal()
        {
            if (!HasBar) return;
            fadeTimer.Stop();
            fadeTimer.Start();
            if (barAlpha >= 0.999f) return;
            Motion.To(this, "alpha", barAlpha, 1f, 110, v => { barAlpha = v; Repaint(); }, Motion.EaseOut, allowHidden: true);
        }

        void FadeTick()
        {
            fadeTimer.Stop();
            if (drag || barHover) { fadeTimer.Start(); return; }
            Motion.To(this, "alpha", barAlpha, 0f, 320, v => { barAlpha = v; Repaint(); }, Motion.EaseOut, allowHidden: true);
        }

        Rectangle Thumb()
        {
            int top = BarTop, h = BarH, th = Math.Max(S(30), (int)((long)h * h / Math.Max(1, ContentH)));
            int ty = top + (int)((long)(h - th) * Value / Math.Max(1, max()));
            return new Rectangle(owner.Width - S(12), ty, S(12), th);
        }

        public void DrawBar(Graphics g)
        {
            if (!HasBar || barAlpha < 0.01f) return;
            var t = Thumb();
            float k = drag ? 1f : barHoverT;
            float w = Motion.Lerp(S(3), S(6), k);
            Color c = Motion.Lerp(Theme.Dim, Theme.Sub, k);
            int a = (int)Math.Round(Math.Min(255f, 210f * barAlpha));
            Theme.Fill(g, new RectangleF(owner.Width - S(2) - w, t.Y, w, t.Height), Color.FromArgb(a, c.R, c.G, c.B), w / 2f);
        }

        void DragTo(int y)
        {
            var t = Thumb();
            float f = Math.Max(0, Math.Min(1, (y - BarTop - grab) / (float)Math.Max(1, BarH - t.Height)));
            Motion.Cancel(this, "scroll");
            target = pos = Clamp(f * max());
            Reveal();
            owner.Invalidate();
            owner.Update();
        }

        // true = the scroll bar took the event
        public bool MouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !HasBar || !Zone.Contains(e.Location)) return false;
            var t = Thumb();
            grab = t.Contains(e.Location) ? e.Y - t.Y : t.Height / 2;   // a click on the track centres the thumb there
            drag = true;
            owner.Capture = true;
            AnimateBarHover(true);
            DragTo(e.Y);
            return true;
        }

        public bool MouseMove(MouseEventArgs e)
        {
            if (drag) { DragTo(e.Y); return true; }
            bool on = HasBar && Zone.Contains(e.Location);
            if (on != barHover) { barHover = on; AnimateBarHover(on); }
            if (on) Reveal();
            return on;
        }

        public bool MouseUp(MouseEventArgs e)
        {
            if (!drag) return false;
            drag = false;
            owner.Capture = false;
            barHover = HasBar && Zone.Contains(e.Location);
            AnimateBarHover(barHover);
            Reveal();
            return true;
        }

        public void Leave() { if (barHover && !drag) { barHover = false; AnimateBarHover(false); } }
        public void CaptureLost() { if (drag && !owner.Capture) { drag = false; AnimateBarHover(barHover); } }

        // keep inside the content after a resize or a list change
        public void Fit()
        {
            float t = Clamp(target), p = Clamp(pos);
            if (t != target || p != pos) { Motion.Cancel(this, "scroll"); target = t; pos = p; owner.Invalidate(); }
        }

        public void JumpTo(int v) { Motion.Cancel(this, "scroll"); target = pos = Clamp(v); owner.Invalidate(); }

        public void Dispose() { Motion.Cancel(this); fadeTimer.Dispose(); }
    }

    // Custom-drawn dropdown button that opens Blend's dark/OLED PopupMenu (replaces native white ComboBox).
    sealed class PickerDropBtn : MbControl
    {
        readonly string triggerId;
        Font ownedFont;
        float hoverT, pressT, focusT;
        string[] labels = new string[0];
        int selectedIndex = -1;
        public event EventHandler SelectedIndexChanged;

        public PickerDropBtn(float scale, string id) : base(scale)
        {
            triggerId = id;
            BuildFont();
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
        }

        void BuildFont()
        {
            var old = ownedFont;
            ownedFont = Theme.Ui(9.5f, s);
            Font = ownedFont;
            old?.Dispose();
        }

        protected override void OnScaleChanged() => BuildFont();
        public void FitWidth(int minWidth = 82, int padX = 28)
        {
            int tw = TextRenderer.MeasureText(Text ?? "", Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            Size = new Size(Math.Max(S(minWidth), tw + S(padX)), S(34));
        }

        public void SetItems(string[] items)
        {
            labels = items ?? new string[0];
            if (selectedIndex >= labels.Length) selectedIndex = labels.Length - 1;
            Invalidate();
        }

        public int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                int clamped = labels.Length == 0 ? -1 : Math.Max(0, Math.Min(labels.Length - 1, value));
                if (selectedIndex == clamped) return;
                selectedIndex = clamped;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        void OpenMenu()
        {
            if (!Enabled || labels.Length == 0 || PopupMenu.ShouldSwallowTrigger(this, triggerId)) return;
            var rows = new List<PopupItem>(labels.Length);
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                rows.Add(new PopupItem
                {
                    Text = labels[i],
                    Selected = i == selectedIndex,
                    Click = () => SelectedIndex = idx,
                });
            }
            new PopupMenu(s, rows, 10, Math.Max(Width, S(120))).OpenAt(this, ClientRectangle, triggerId);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Motion.To(this, "hover", hoverT, 1f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Motion.To(this, "hover", hoverT, 0f, Motion.HoverMs, v => { hoverT = v; Invalidate(); }, Motion.EaseOut);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 42f, dampingRatio: 0.88f);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            Motion.SpringTo(this, "press", pressT, 1f, v => { pressT = v; Invalidate(); }, naturalFreq: 46f, dampingRatio: 0.88f);
            OpenMenu();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.SpringTo(this, "press", pressT, 0f, v => { pressT = v; Invalidate(); }, naturalFreq: 38f, dampingRatio: 0.82f);
        }
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Motion.To(this, "focus", focusT, 1f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Motion.To(this, "focus", focusT, 0f, Motion.HoverMs, v => { focusT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { OpenMenu(); e.Handled = true; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Bg);
            float settleY = Enabled ? Motion.Clamp01(pressT) * Math.Max(1f, 1f * s) : 0f;
            float bh = Math.Max(2f, Height - 1.5f - Math.Max(1f, 1f * s));
            var body = new RectangleF(0.5f, 0.5f + settleY, Math.Max(2f, Width - 1.5f), bh);
            float rad = S(8);
            if (!Enabled)
            {
                Theme.Fill(g, body, Theme.CardSoft, rad);
                Color baseEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, body, baseEdge, rad, Math.Max(1, s));
            }
            else
            {
                Surface.DrawElevatedCard(g, body, rad, s, hoverT, pressT, focusT);
            }
            string text = selectedIndex >= 0 && selectedIndex < labels.Length ? labels[selectedIndex] : "";
            var tr = new Rectangle(S(11), (int)Math.Round(settleY), Math.Max(0, Width - S(30)), (int)Math.Round(bh) + 1);
            TextRenderer.DrawText(g, text, Font, tr, Enabled ? Theme.Text : Theme.Dim, Ux.L);
            // small downward chevron
            float cx = Width - S(13), cy = body.Y + body.Height / 2f + pressT * 0.6f * s;
            float cw = S(3.5f), ch = S(2f);
            using (var pen = new Pen(Enabled ? Motion.Lerp(Theme.Sub, Theme.Text, hoverT * 0.5f) : Theme.Dim, Math.Max(1.3f, 1.3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(cx - cw, cy - ch), new PointF(cx, cy + ch), new PointF(cx + cw, cy - ch) });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); ownedFont?.Dispose(); ownedFont = null; }
            base.Dispose(disposing);
        }
    }

    // Themed dark/OLED modal dialog replacing native white MessageBox.Show.
    sealed class BlendDialog : Form
    {
        public static Func<string, string, MessageBoxButtons, DialogResult> TestHandler { get; set; }

        float s;
        readonly string bodyText;
        readonly MessageBoxButtons kind;
        readonly List<FlatBtn> btns = new List<FlatBtn>();
        Font fBody;
        Rectangle cardRect, bodyRect;

        int S(float v) => (int)Math.Round(v * s);

        BlendDialog(float scale, string text, string title, MessageBoxButtons buttons, string customConfirm = null, string customCancel = null, bool confirmPrimary = true)
        {
            s = scale > 0.25f ? scale : Dpi.Primary;
            bodyText = text ?? "";
            kind = buttons;
            Text = string.IsNullOrWhiteSpace(title) ? "Blend" : title;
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

            fBody = Theme.Ui(9.75f, s);

            void AddBtn(string label, DialogResult res, bool primary)
            {
                var b = new FlatBtn(label, s, primary) { Tag = res, BackColor = Theme.Bg };
                b.Click += (o, e) => { DialogResult = res; Close(); };
                btns.Add(b);
                Controls.Add(b);
            }

            if (!string.IsNullOrWhiteSpace(customConfirm) && !string.IsNullOrWhiteSpace(customCancel))
            {
                AddBtn(customCancel, DialogResult.Cancel, !confirmPrimary);
                AddBtn(customConfirm, DialogResult.OK, confirmPrimary);
            }
            else
            {
                switch (buttons)
                {
                    case MessageBoxButtons.OKCancel:
                        AddBtn("OK", DialogResult.OK, true);
                        AddBtn("Cancel", DialogResult.Cancel, false);
                        break;
                    case MessageBoxButtons.YesNo:
                        AddBtn("Yes", DialogResult.Yes, true);
                        AddBtn("No", DialogResult.No, false);
                        break;
                    case MessageBoxButtons.YesNoCancel:
                        AddBtn("Yes", DialogResult.Yes, true);
                        AddBtn("No", DialogResult.No, false);
                        AddBtn("Cancel", DialogResult.Cancel, false);
                        break;
                    default:
                        AddBtn("OK", DialogResult.OK, true);
                        break;
                }
            }
            Layout_();
        }

        void SetScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            var old = fBody;
            fBody = Theme.Ui(9.75f, s);
            old?.Dispose();
            foreach (var b in btns) b.SetScale(s);
            Layout_();
            Invalidate();
        }

        const TextFormatFlags BodyFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        void Layout_()
        {
            int w = S(452), pad = S(20), cardPad = S(16), inner = w - 2 * pad - 2 * cardPad;
            int bh = Math.Max(S(26), TextRenderer.MeasureText(bodyText, fBody, new Size(inner, int.MaxValue), BodyFlags).Height + S(4));
            cardRect = new Rectangle(pad, pad, w - 2 * pad, bh + 2 * cardPad);
            bodyRect = new Rectangle(cardRect.X + cardPad, cardRect.Y + cardPad, inner, bh);
            int y = cardRect.Bottom + S(18);
            int btnH = S(34), gap = S(8);
            int x = w - pad;
            for (int i = btns.Count - 1; i >= 0; i--)
            {
                btns[i].FitWidth(88, 28);
                int bw = btns[i].Width;
                x -= bw;
                btns[i].SetBounds(x, y, bw, btnH);
                x -= gap;
            }
            ClientSize = new Size(w, y + btnH + pad);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Surface.DrawElevatedCard(g, cardRect, S(10), s);
            TextRenderer.DrawText(g, bodyText, fBody, bodyRect, Theme.Text, BodyFlags);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                SetScale(newScale);
                Location = new Point(suggested.X, suggested.Y);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = kind == MessageBoxButtons.OK ? DialogResult.OK : kind == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.Cancel;
                Close();
                return true;
            }
            if (keyData == Keys.Enter && !(ActiveControl is FlatBtn))
            {
                DialogResult = (DialogResult)btns[0].Tag;
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fBody?.Dispose(); fBody = null; }
            base.Dispose(disposing);
        }

        internal static BlendDialog CreateForRender(float scale, string text, string title, MessageBoxButtons buttons) =>
            new BlendDialog(scale, text, title, buttons);

        public static DialogResult Show(IWin32Window owner, string text, string title = "Blend", MessageBoxButtons buttons = MessageBoxButtons.OK, float scale = 0)
        {
            if (TestHandler != null) return TestHandler(text, title, buttons);
            float sc = scale > 0.25f ? scale : owner is Control oc && oc.IsHandleCreated ? Dpi.ForWindow(oc.Handle) : Dpi.Primary;
            using (var d = new BlendDialog(sc, text, title, buttons))
            {
                if (owner is Form f) d.TopMost = f.TopMost;
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                return owner != null ? d.ShowDialog(owner) : d.ShowDialog();
            }
        }

        public static DialogResult ShowConfirm(IWin32Window owner, string text, string title, string confirmLabel, string cancelLabel, bool confirmIsPrimary = false, float scale = 0)
        {
            if (TestHandler != null) return TestHandler(text, title, MessageBoxButtons.OKCancel);
            float sc = scale > 0.25f ? scale : owner is Control oc && oc.IsHandleCreated ? Dpi.ForWindow(oc.Handle) : Dpi.Primary;
            using (var d = new BlendDialog(sc, text, title, MessageBoxButtons.OKCancel, confirmLabel, cancelLabel, confirmIsPrimary))
            {
                if (owner is Form f) d.TopMost = f.TopMost;
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                return owner != null ? d.ShowDialog(owner) : d.ShowDialog();
            }
        }
    }
}
