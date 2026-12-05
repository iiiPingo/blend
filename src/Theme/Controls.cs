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
        public const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        public const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        public const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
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
                Motion.To(this, "on", onT, on ? 1f : 0f, Motion.PopupMs, v => { onT = v; Invalidate(); }, Motion.EaseInOut);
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
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled)
                Motion.To(this, "press", pressT, 1f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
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
            float rad = pill.Height / 2f;

            if (focusT > 0.01f && Enabled)
                Theme.DrawFocusRing(g, pill, rad, focusT, s);

            if (onT < 0.999f)
            {
                Color offBg = Enabled ? Motion.Lerp(Theme.CardSoft, Theme.CardHi, hoverT * 0.6f) : Theme.CardSoft;
                if (pressT > 0.01f && Enabled) offBg = Motion.Lerp(offBg, Theme.CardPress, pressT);
                Theme.Fill(g, pill, offBg, rad);
                Color offEdge = Enabled ? Motion.Lerp(Theme.Sub, Theme.Text, Math.Max(hoverT * 0.4f, focusT)) : Theme.Dim;
                Theme.Stroke(g, pill, offEdge, rad, Math.Max(1, s));
            }
            if (onT > 0.001f)
            {
                if (!Enabled)
                {
                    Theme.Fill(g, pill, Color.FromArgb((int)Math.Round(255 * onT), Theme.Dim), rad);
                }
                else if (onT >= 0.999f)
                {
                    Theme.FillAccent(g, pill, rad, hoverT, pressT, topHighlight: true);
                }
                else
                {
                    Color topC = Color.FromArgb((int)Math.Round(255 * onT), Motion.Lerp(Theme.AccentTop, Theme.AccentHoverTop, hoverT));
                    Color botC = Color.FromArgb((int)Math.Round(255 * onT), Motion.Lerp(Theme.AccentBottom, Theme.AccentHoverBottom, hoverT));
                    Theme.FillGradient(g, pill, topC, botC, rad);
                    Theme.DrawTopHighlight(g, pill, rad, Color.FromArgb((int)Math.Round(Theme.TopHighlightAccent.A * onT), 255, 255, 255));
                }
            }

            float d = Motion.Lerp(S(12), S(14), onT);
            float offX = pill.X + S(4);
            float onX = pill.Right - S(3) - d;
            float kx = Motion.Lerp(offX, onX, onT);
            Color knobCol = Enabled ? Motion.Lerp(Motion.Lerp(Theme.Sub, Theme.Text, hoverT * 0.4f), Theme.Ink, onT) : Theme.Dim;
            g.FillEllipse(Theme.Brush(knobCol), kx, pill.Y + (pill.Height - d) / 2f, d, d);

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
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled)
                Motion.To(this, "press", pressT, 1f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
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
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            var sr = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f));
            float rad = S(7);
            Color fg;
            if (!Enabled)
            {
                fg = Theme.Dim;
                Theme.Fill(g, r, Theme.CardSoft, rad);
                Color edge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, sr, edge, rad, Math.Max(1, s));
            }
            else if (Primary)
            {
                fg = Theme.Ink;
                Theme.FillAccent(g, r, rad, hoverT, pressT, topHighlight: true);
                if (focusT > 0.01f)
                    Theme.Stroke(g, sr, Color.FromArgb((int)Math.Round(220 * focusT), Theme.Text), rad, Math.Max(1, s));
            }
            else
            {
                fg = Theme.Text;
                Color bg = Motion.Lerp(Theme.Card, Theme.CardHi, hoverT);
                if (pressT > 0.001f) bg = Motion.Lerp(bg, Theme.CardPress, pressT);
                Theme.Fill(g, r, bg, rad);
                Theme.DrawTopHighlight(g, r, rad);
                Color baseEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Color edge = Motion.Lerp(baseEdge, Theme.BorderHover, hoverT);
                Theme.Stroke(g, sr, edge, rad, Math.Max(1, s));
                if (focusT > 0.01f)
                    Theme.DrawFocusRing(g, sr, rad, focusT, s);
            }
            TextRenderer.DrawText(g, Text, Font, r, fg, Ux.C);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); ownedFont?.Dispose(); ownedFont = null; }
            base.Dispose(disposing);
        }
    }
    // Smooth scrolling for the owner-drawn lists: the wheel moves a target, the view eases toward it at ~60 fps.
    // Uses the real wheel delta, so touchpads scroll by the pixel instead of a whole step.
    sealed class SmoothScroller : IDisposable
    {
        readonly Control owner;
        readonly Timer timer = new Timer { Interval = 10 };
        readonly Func<int> max;
        readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        const double Ms = 220;   // each notch glides for this long, easing out (time-based, so slow frames never jump)
        float pos, target, from;

        public SmoothScroller(Control c, Func<int> maxScroll)
        {
            owner = c;
            max = maxScroll;
            timer.Tick += (o, e) => Step();
        }

        public int Value => (int)Math.Round(pos);

        float Clamp(float v) => Math.Max(0, Math.Min(Math.Max(0, max()), v));

        public void Wheel(int delta, float pixelsPerNotch)
        {
            if (Math.Abs(delta) < 120 || !Motion.AnimationsEnabled)
            {
                // touchpad or reduced motion: follow 1:1 with no glide
                timer.Stop();
                target = pos = from = Clamp(pos - delta * pixelsPerNotch / 120f);
                owner.Invalidate();
                owner.Update();
                return;
            }
            from = pos;
            target = Clamp(target - delta * pixelsPerNotch / 120f);
            clock.Restart();
            if (!timer.Enabled) timer.Start();
            Step();
        }

        // ---- scroll bar: drawn by the owner via DrawBar, dragged or clicked through the Mouse* calls
        public Func<float, int> S = v => (int)Math.Round(v);
        public Func<int> TopInset = () => 0;
        bool drag, barHover;
        float barHoverT;
        int grab;
        public bool Dragging => drag;
        int BarTop => Math.Max(0, TopInset());
        int BarH => Math.Max(1, owner.Height - BarTop);
        int ContentH => Math.Max(0, max()) + BarH;
        bool HasBar => max() > 0;
        Rectangle Zone => new Rectangle(owner.Width - S(12), BarTop, S(12), BarH);

        void AnimateBarHover(bool big)
        {
            Motion.To(this, "bar", barHoverT, big ? 1f : 0f, Motion.HoverMs, v =>
            {
                barHoverT = v;
                if (!owner.IsDisposed) owner.Invalidate();
            }, Motion.EaseOut);
        }

        Rectangle Thumb()
        {
            int top = BarTop, h = BarH, th = Math.Max(S(30), (int)((long)h * h / Math.Max(1, ContentH)));
            int ty = top + (int)((long)(h - th) * Value / Math.Max(1, max()));
            return new Rectangle(owner.Width - S(12), ty, S(12), th);
        }

        public void DrawBar(Graphics g)
        {
            if (!HasBar) return;
            var t = Thumb();
            float k = drag ? 1f : barHoverT;
            float w = Motion.Lerp(S(3), S(6), k);
            Color c = Motion.Lerp(Theme.Border, Theme.Sub, k);
            Theme.Fill(g, new RectangleF(owner.Width - S(2) - w, t.Y, w, t.Height), c, w / 2f);
        }

        void DragTo(int y)
        {
            var t = Thumb();
            float f = Math.Max(0, Math.Min(1, (y - BarTop - grab) / (float)Math.Max(1, BarH - t.Height)));
            timer.Stop();
            target = pos = from = Clamp(f * max());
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
            return on;
        }

        public bool MouseUp(MouseEventArgs e)
        {
            if (!drag) return false;
            drag = false;
            owner.Capture = false;
            barHover = HasBar && Zone.Contains(e.Location);
            AnimateBarHover(barHover);
            return true;
        }

        public void Leave() { if (barHover && !drag) { barHover = false; AnimateBarHover(false); } }
        public void CaptureLost() { if (drag && !owner.Capture) { drag = false; AnimateBarHover(barHover); } }

        // keep inside the content after a resize or a list change
        public void Fit()
        {
            float t = Clamp(target), p = Clamp(pos);
            if (t != target || p != pos) { target = t; pos = p; owner.Invalidate(); }
        }

        public void JumpTo(int v) { target = pos = Clamp(v); timer.Stop(); owner.Invalidate(); }

        void Step()
        {
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / Ms);
            pos = (float)(from + (target - from) * (1 - Math.Pow(1 - t, 3)));
            if (t >= 1) { pos = target; timer.Stop(); }
            owner.Invalidate();
            owner.Update();
        }

        public void Dispose() { Motion.Cancel(this); timer.Dispose(); }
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
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            Motion.To(this, "press", pressT, 1f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
            OpenMenu();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Motion.To(this, "press", pressT, 0f, Motion.PressMs, v => { pressT = v; Invalidate(); }, Motion.EaseOut);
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
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            var sr = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f));
            float rad = S(8);
            Color bg = !Enabled ? Theme.CardSoft : Motion.Lerp(Theme.Card, Theme.CardHi, hoverT);
            if (Enabled && pressT > 0.001f) bg = Motion.Lerp(bg, Theme.CardPress, pressT);
            Theme.Fill(g, r, bg, rad);
            if (Enabled) Theme.DrawTopHighlight(g, r, rad);
            Color baseEdge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Color edge = Enabled ? Motion.Lerp(baseEdge, Theme.BorderHover, hoverT) : baseEdge;
            Theme.Stroke(g, sr, edge, rad, Math.Max(1, s));
            if (Enabled && focusT > 0.01f)
                Theme.DrawFocusRing(g, sr, rad, focusT, s);
            string text = selectedIndex >= 0 && selectedIndex < labels.Length ? labels[selectedIndex] : "";
            var tr = new Rectangle(S(11), 0, Math.Max(0, Width - S(30)), Height);
            TextRenderer.DrawText(g, text, Font, tr, Enabled ? Theme.Text : Theme.Dim, Ux.L);
            // small downward chevron
            float cx = Width - S(13), cy = Height / 2f;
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
            Theme.Fill(g, cardRect, Theme.Card, S(10));
            Theme.DrawTopHighlight(g, cardRect, S(10));
            Theme.Stroke(g, new RectangleF(cardRect.X + 0.5f, cardRect.Y + 0.5f, cardRect.Width - 1, cardRect.Height - 1),
                Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10), Math.Max(1, s));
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
