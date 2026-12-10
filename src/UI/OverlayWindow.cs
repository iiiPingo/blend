using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    interface ILayeredOverlayContent
    {
        bool IsLayeredHosted { get; set; }
        float DpiScale { get; }
        float CornerRadiusPx { get; }
        void PaintLayered(Graphics g, bool floating);
        event Action LayeredInvalidated;
    }

    // A floating HUD bar over libmpv's surface, composited via 32-bit premultiplied per-pixel alpha
    // (UpdateLayeredWindow) with a paired click-through cinematic scrim + feathered drop shadow backdrop.
    // Never activates (keyboard stays with MainForm) and hides completely when auto-hidden (0% idle cost).
    sealed class OverlayWindow : Form
    {
        readonly Control content;
        readonly ILayeredOverlayContent layeredContent;
        readonly bool rounded;
        readonly double full;
        readonly int slideDir;       // -1 = slide down from top, +1 = slide up from bottom, 0 = fade only
        readonly int slideBasePx;
        public const double FadeInMs = 80, FadeOutMs = 180 / 1.38;

        readonly Surface.LayeredPresenter presenter = new Surface.LayeredPresenter();
        readonly Surface.LayeredPopupWindow backdrop = new Surface.LayeredPopupWindow(clickThrough: true);      // the full-width scrim
        readonly Surface.LayeredPopupWindow dockShadow = new Surface.LayeredPopupWindow(clickThrough: true);    // bottom dock only: slides with it

        Rectangle restBounds;
        // where the bar settles once any slide in or out is over
        public Rectangle RestBounds => restBounds.IsEmpty ? Bounds : restBounds;
        Rectangle videoScreenBounds;
        float animT;
        int currentDy;
        bool wanted;
        bool repaintQueued;
        bool showingIn;

        public OverlayWindow(Control content, bool rounded, double opacity, int slideDir = 0, int slidePx = 0)
        {
            this.content = content;
            layeredContent = content as ILayeredOverlayContent;
            this.rounded = rounded;
            full = Math.Max(0.05, Math.Min(1.0, opacity));
            this.slideDir = slideDir;
            slideBasePx = slidePx > 0 ? slidePx : (slideDir < 0 ? 10 : slideDir > 0 ? 12 : 0);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bar;

            if (layeredContent != null)
            {
                layeredContent.IsLayeredHosted = true;
                layeredContent.LayeredInvalidated += OnContentInvalidated;
            }

            // The content stays a docked child even though only the layered bitmap is seen: the sprite's alpha
            // decides whether this window is hit at all, then Windows hands the mouse to the child under it.
            // So the content takes its own input, and nothing is forwarded from here.
            content.Dock = DockStyle.Fill;
            Controls.Add(content);
        }

        public bool Wanted => wanted;
        public float AnimProgress => animT;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Surface.WS_EX_TOOLWINDOW | Surface.WS_EX_NOACTIVATE | Surface.WS_EX_LAYERED;
                return cp;
            }
        }

        float CurrentScale => layeredContent != null ? Math.Max(0.5f, layeredContent.DpiScale) : Dpi.Primary;
        int S(float v) => (int)Math.Round(v * CurrentScale);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyEdge();
        }

        public void ApplyEdge()
        {
            if (Visible && IsHandleCreated)
                CompositeNow();
        }

        public int Redraws => presenter.Uploads;
        public int ScrimPaints => backdrop.Paints;
        public int ShadowPaints => dockShadow.Paints;
        public Rectangle ScrimBoundsForTest => backdrop.Bounds;
        public Rectangle ShadowBoundsForTest => dockShadow.Bounds;

        // One layout pass for the floating bars. A bar that keeps its size is only moved, together with its
        // shadows, in a single batch: no painting and no bitmap upload, so dragging the window stays smooth.
        public static void Arrange(Rectangle video, params (OverlayWindow Bar, Rectangle Target)[] bars)
        {
            var moves = new Surface.WindowMoves();
            var reshade = new System.Collections.Generic.List<OverlayWindow>(2);
            foreach (var b in bars)
                if (b.Bar.Place(video, b.Target, moves)) reshade.Add(b.Bar);
            moves.Commit();
            foreach (var bar in reshade) bar.UpdateBackdrop();
        }

        // true when the shadows still need a look after the batch (the video changed in some other way than moving along)
        bool Place(Rectangle video, Rectangle target, Surface.WindowMoves moves)
        {
            var oldVideo = videoScreenBounds;
            var oldRest = restBounds;
            bool resized = oldRest.IsEmpty || target.Size != oldRest.Size || Bounds.Size != target.Size;
            if (!resized && target == oldRest && video == oldVideo) return false;
            videoScreenBounds = video;
            restBounds = target;
            if (resized)
            {
                if (content != null && !content.IsDisposed && content.Dock == DockStyle.Fill && content.Size != target.Size)
                    content.Size = target.Size;
                ApplyAnim(animT);       // paints the bar and its shadows when shown
                return false;
            }

            var delta = new Point(target.X - oldRest.X, target.Y - oldRest.Y);
            if (!delta.IsEmpty)
            {
                var to = new Point(target.X, target.Y + currentDy);
                if (IsHandleCreated) moves.Add(Handle, to);
                else Location = to;
            }
            bool together = video.Size == oldVideo.Size && video.X - oldVideo.X == delta.X && video.Y - oldVideo.Y == delta.Y;
            if (!together) return Visible && IsHandleCreated;
            backdrop.QueueMove(delta, moves);
            dockShadow.QueueMove(delta, moves);
            return false;
        }

        void OnContentInvalidated()
        {
            if (!Visible || !IsHandleCreated || IsDisposed || layeredContent == null || !layeredContent.IsLayeredHosted)
                return;
            if (repaintQueued) return;
            repaintQueued = true;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    repaintQueued = false;
                    if (Visible && IsHandleCreated && !IsDisposed)
                        CompositeNow();
                }));
            }
            catch { repaintQueued = false; }
        }

        void ApplyAnim(float rawT)
        {
            animT = Motion.Clamp01(rawT);
            int dy = 0;
            if (slideDir != 0 && Motion.AnimationsEnabled && !restBounds.IsEmpty)
            {
                // On show, position settles slightly ahead of alpha tail so window bounds reach exact rest early
                float posProgress = showingIn
                    ? Math.Min(1f, animT / 0.88f)
                    : animT;
                dy = (int)Math.Round(slideDir * S(slideBasePx) * (1f - posProgress));
            }
            currentDy = dy;

            if (!restBounds.IsEmpty)
            {
                var want = new Rectangle(restBounds.X, restBounds.Y + dy, restBounds.Width, restBounds.Height);
                if (Bounds != want) Bounds = want;
            }

            if (Visible && IsHandleCreated)
                CompositeNow();
        }

        void CompositeNow()
        {
            if (!IsHandleCreated || IsDisposed || Width < 1 || Height < 1) return;
            byte masterA = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255 * full * animT)));
            var bmp = presenter.EnsureCanvas(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                if (layeredContent != null && Controls.Contains(content))
                    layeredContent.PaintLayered(g, floating: true);
                else if (content != null && !content.IsDisposed)
                    content.DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            }
            presenter.Present(Handle, Location, masterA);
            UpdateBackdrop();
        }

        void HideShadows()
        {
            backdrop.Hide();
            dockShadow.Hide();
        }

        // The scrim and the dock's shadow are painted once per size, DPI and theme; bar repaints, fades, slides and
        // window moves reuse those bitmaps.
        void UpdateBackdrop()
        {
            if (!Visible || !IsHandleCreated || IsDisposed || animT <= 0.01f)
            {
                HideShadows();
                return;
            }

            Rectangle vid = !videoScreenBounds.IsEmpty ? videoScreenBounds : Bounds;
            if (vid.Width < 4 || vid.Height < 4) { HideShadows(); return; }

            byte scrimAlpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255 * animT)));
            IntPtr ownerHwnd = Owner != null && Owner.IsHandleCreated ? Owner.Handle : IntPtr.Zero;
            object scrimKey = (CurrentScale, Theme.Mode);

            if (!rounded && slideDir < 0)
            {
                // Top cinematic edge scrim spanning full video width behind TopBar
                int sh = Math.Min(S(88), Math.Max(Height + S(8), vid.Height / 2));
                var scrimRect = new Rectangle(vid.X, vid.Y, vid.Width, sh);
                backdrop.ShowCached(ownerHwnd, scrimRect, scrimRect, scrimAlpha, scrimKey, (g, sz) =>
                {
                    Surface.DrawCinematicScrim(g, new Rectangle(0, 0, sz.Width, sz.Height), fromTop: true, maxAlpha: 164);
                }, insertBehindHwnd: Handle);
            }
            else if (rounded)
            {
                // Multi-pass feathered floating dock shadow right behind BottomBar...
                float rad = layeredContent != null ? layeredContent.CornerRadiusPx : S(18);
                float spread = S(20);
                float offY = S(6);
                int pad = (int)Math.Ceiling(spread * 1.1f) + 2;
                var full = Rectangle.FromLTRB(Left - pad, Top - pad, Right + pad, Bottom + pad + (int)offY);
                var dockLocal = new RectangleF(pad, pad, Width, Height);
                dockShadow.ShowCached(ownerHwnd, full, vid, scrimAlpha, (CurrentScale, Theme.Mode, rad), (g, sz) =>
                {
                    Surface.DrawFeatheredShadow(g, dockLocal, rad, spread, offY, 1f);
                }, insertBehindHwnd: Handle);

                // ...over the bottom cinematic edge scrim
                int sh = Math.Min(S(142), Math.Max(Height + S(28), vid.Height * 3 / 5));
                var scrimRect = new Rectangle(vid.X, vid.Bottom - sh, vid.Width, sh);
                backdrop.ShowCached(ownerHwnd, scrimRect, scrimRect, scrimAlpha, scrimKey, (g, sz) =>
                {
                    Surface.DrawCinematicScrim(g, new Rectangle(0, 0, sz.Width, sz.Height), fromTop: false, maxAlpha: 176);
                }, insertBehindHwnd: dockShadow.Visible ? dockShadow.Handle : Handle);
            }
        }

        public void Retheme()
        {
            BackColor = Theme.Bar;
            if (content != null && !content.IsDisposed) content.Invalidate();
            if (Visible && IsHandleCreated) CompositeNow();
        }

        public void DetachContent()
        {
            if (layeredContent != null) layeredContent.IsLayeredHosted = false;
            if (content != null && Controls.Contains(content)) Controls.Remove(content);
            HideShadows();
        }

        public void AttachContent()
        {
            if (content == null || content.IsDisposed) return;
            if (layeredContent != null) layeredContent.IsLayeredHosted = true;
            content.Dock = DockStyle.Fill;
            if (!Controls.Contains(content)) Controls.Add(content);
            if (!restBounds.IsEmpty) content.Size = restBounds.Size;
        }

        public void SetShown(Form owner, bool show, bool instant = false)
        {
            if (show == wanted && !instant) return;
            wanted = show;
            showingIn = show;

            if (show && !Visible)
            {
                animT = instant || !Motion.AnimationsEnabled ? 1f : 0.02f;
                if (!restBounds.IsEmpty)
                {
                    int startDy = instant || !Motion.AnimationsEnabled ? 0 : slideDir * S(slideBasePx);
                    Bounds = new Rectangle(restBounds.X, restBounds.Y + startDy, restBounds.Width, restBounds.Height);
                }
                if (Owner == null) Show(owner); else Visible = true;
                ApplyAnim(animT);
            }

            if (instant || !Motion.AnimationsEnabled)
            {
                Motion.Cancel(this, "show");
                if (show)
                {
                    showingIn = false;
                    ApplyAnim(1f);
                }
                else
                {
                    animT = 0f;
                    HideShadows();
                    Hide();
                }
            }
            else if (Visible)
            {
                double ms = show ? Motion.BarInMs : Motion.BarOutMs;
                float from = animT;
                float to = show ? 1f : 0f;
                // Drive progress with Quintic ease-out for both silky entrance (~210ms) and gentle auto-hide (~230ms)
                Motion.To(this, "show", from, to, ms, ApplyAnim, Motion.EaseOutQuint, () =>
                {
                    showingIn = false;
                    if (!wanted && !IsDisposed)
                    {
                        HideShadows();
                        Hide();
                    }
                    else if (wanted && !IsDisposed)
                    {
                        ApplyAnim(1f);
                    }
                }, allowHidden: true);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)Native.MA_NOACTIVATE;
                var o = Owner;
                if (o != null && Form.ActiveForm == null) o.BeginInvoke((Action)o.Activate);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideShadows(); Hide(); }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                backdrop.Dispose();
                dockShadow.Dispose();
                presenter.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // In-window bottom container for BottomBar when "Show progress bar in screen share" is enabled.
    // Sits docked below VideoHost (zero overlap with mpv's DXGI surface) so window capture (Discord/OBS)
    // includes the playback bar cleanly with no flicker or mouse-input interference.
    sealed class DockBarHost : Control
    {
        public DockBarHost()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Dock = DockStyle.Bottom;
            BackColor = Theme.Bar;
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillGradient(g, new RectangleF(0, 0, Width, Height), Theme.GlassTop, Theme.GlassBottom, 0f);
            Color topRim = Theme.Mode == ThemeMode.Oled ? Theme.Hairline : Color.FromArgb(34, 255, 255, 255);
            g.DrawLine(Theme.CachedPen(topRim, 1f), 0, 0, Width, 0);
        }
    }

    // Smoked-glass floating hover tooltip above BottomBar / below TopBar (32-bit UpdateLayeredWindow + feathered shadow).
    sealed class HintWindow : Form
    {
        float s;
        readonly Timer delay = new Timer { Interval = 420 };
        readonly Surface.LayeredPresenter presenter = new Surface.LayeredPresenter();
        readonly Surface.LayeredPopupWindow shadowWin = new Surface.LayeredPopupWindow(clickThrough: true);
        Control target;
        Rectangle anchor;
        string text;
        bool above;
        float fadeT;

        public HintWindow(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            // on top through WS_EX_TOPMOST, not TopMost = true: that takes focus when the window shows, which closed popups
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            delay.Tick += (o, e) => { delay.Stop(); Log.Safe(Pop); };
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { s = scale; }
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Surface.WS_EX_TOOLWINDOW | Surface.WS_EX_NOACTIVATE | Surface.WS_EX_TRANSPARENT | Surface.WS_EX_LAYERED | Surface.WS_EX_TOPMOST;
                return cp;
            }
        }

        public void Point(Control c, Rectangle clientRect, string message, bool showAbove)
        {
            Cancel();
            if (c == null || string.IsNullOrEmpty(message)) return;
            target = c; anchor = clientRect; text = message; above = showAbove;
            delay.Start();
        }

        public void Cancel()
        {
            delay.Stop();
            Motion.Cancel(this, "fade");
            shadowWin.Hide();
            if (Visible) Hide();
        }

        void Pop()
        {
            if (target == null || target.IsDisposed || !target.Visible) return;
            var r = target.RectangleToScreen(anchor);
            var wa = Screen.FromRectangle(r).WorkingArea;
            using (var f = Theme.UiSemi(8.75f, s))
            {
                int w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(24);
                Size = new Size(Math.Min(w, Math.Max(S(120), wa.Width - S(16))), S(28));
            }
            int x = Math.Max(wa.Left + S(4), Math.Min(wa.Right - Width - S(4), r.X + (r.Width - Width) / 2));
            int restY = above ? r.Top - Height - S(10) : r.Bottom + S(8);
            int slide = above ? S(6) : -S(6);
            fadeT = Motion.AnimationsEnabled ? 0.02f : 1f;
            Location = new Point(x, Motion.AnimationsEnabled ? restY + slide : restY);
            if (!Visible) { Show(); Native.RaiseTopMost(Handle); }
            PresentHint(Location, fadeT);
            if (Motion.AnimationsEnabled)
            {
                Motion.To(this, "fade", 0f, 1f, Motion.HoverMs, v =>
                {
                    if (IsDisposed || !Visible) return;
                    fadeT = v;
                    var loc = new Point(x, restY + (int)Math.Round(slide * (1f - v)));
                    Location = loc;
                    PresentHint(loc, v);
                }, Motion.EaseOutQuint, allowHidden: true);
            }
        }

        void PresentHint(Point loc, float alphaT)
        {
            if (!IsHandleCreated || IsDisposed || Width < 2 || Height < 2) return;
            byte a = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(250 * Motion.Clamp01(alphaT))));
            var bmp = presenter.EnsureCanvas(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                PaintHint(g);
            }
            presenter.Present(Handle, loc, a);

            int pad = S(12);
            var shRect = new Rectangle(loc.X - pad, loc.Y - pad, Width + pad * 2, Height + pad * 2);
            float rad = Height / 2f;
            shadowWin.RenderAndShow(IntPtr.Zero, shRect, a, (g, sz) =>
            {
                Surface.DrawFeatheredShadow(g, new RectangleF(pad, pad, Width, Height), rad, S(10), S(3), 0.85f);
            }, insertBehindHwnd: Handle);
        }

        void PaintHint(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float rad = Height / 2f;
            Surface.DrawSmokedGlass(g, new RectangleF(0, 0, Width, Height), rad, 238, s);
            using (var f = Theme.UiSemi(8.75f, s))
                Surface.DrawText(g, text ?? "", f, new RectangleF(S(8), 0, Width - S(16), Height), Theme.Text, Ux.C);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.MenuBack);
            PaintHint(e.Graphics);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                delay.Dispose();
                shadowWin.Dispose();
                presenter.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Ultra-slim click-through 2px accent progress strip flush along the top edge of Blend while
    // downloading a stream and TopBar is auto-hidden. Never activates and never blocks resize/drag.
    sealed class TopProgressStrip : Form
    {
        double percent;

        public TopProgressStrip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bar;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                return cp;
            }
        }

        public void SetProgress(double pct)
        {
            double clamped = Math.Max(0, Math.Min(100, pct));
            if (Math.Abs(clamped - percent) < 0.05) return;
            percent = clamped;
            if (Visible) Invalidate();
        }

        public void SetShown(Form owner, bool show)
        {
            if (show)
            {
                if (!Visible)
                {
                    if (Owner == null && owner != null) Show(owner);
                    else Visible = true;
                }
                Invalidate();
            }
            else if (Visible)
            {
                Hide();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bar);
            using (var track = new SolidBrush(Color.FromArgb(40, Theme.Accent)))
                g.FillRectangle(track, 0, 0, Width, Height);
            double frac = Math.Max(0, Math.Min(100, percent)) / 100.0;
            int fillW = frac > 0 ? Math.Max(2, (int)Math.Round(Width * frac)) : 0;
            if (fillW > 0)
            {
                using (var fill = new SolidBrush(Theme.Accent))
                    g.FillRectangle(fill, 0, 0, Math.Min(Width, fillW), Height);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            base.OnFormClosing(e);
        }
    }

    enum PlaybackGlyphKind { Play, Pause, SeekForward, SeekBack }

    /// <summary>
    /// Subtle cinematic center-screen feedback glyph (translucent frosted-glass circle + crisp vector icon)
    /// that scales 0.86 -> 1.04 and fades out over ~360ms on Play/Pause toggle or keyboard seek.
    /// Click-through WS_EX_TRANSPARENT | WS_EX_NOACTIVATE NativeWindow; disabled when Windows Animation effects are off.
    /// </summary>
    sealed class PlaybackGlyph : IDisposable
    {
        public const double PulseMs = 360;

        float s;
        readonly Surface.LayeredPopupWindow popup = new Surface.LayeredPopupWindow(clickThrough: true);
        IntPtr ownerHwnd;
        Rectangle videoBounds;
        PlaybackGlyphKind kind;
        float progress;
        bool active;

        public PlaybackGlyph(float scale)
        {
            s = scale;
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { s = scale; }
        public bool Visible => active && popup.Visible;
        public PlaybackGlyphKind CurrentKind => kind;

        public void Trigger(IntPtr owner, Rectangle screenVideoRect, PlaybackGlyphKind glyphKind)
        {
            if (!Motion.AnimationsEnabled || screenVideoRect.Width < S(120) || screenVideoRect.Height < S(120))
            {
                Dismiss();
                return;
            }
            ownerHwnd = owner;
            videoBounds = screenVideoRect;
            kind = glyphKind;
            active = true;
            progress = 0f;
            RenderStep(0f);

            Motion.To(this, "pulse", 0f, 1f, PulseMs, v =>
            {
                if (!active) return;
                progress = v;
                RenderStep(v);
            }, t => t, () =>
            {
                Dismiss();
            }, allowHidden: true);
        }

        public void Dismiss()
        {
            active = false;
            Motion.Cancel(this, "pulse");
            popup.Hide();
        }

        void RenderStep(float t)
        {
            t = Motion.Clamp01(t);
            // Smooth scale 0.86 -> 1.04 on Quintic ease-out; fast 60ms luminous entrance then velvety fade-out
            float scaleFactor = Motion.Lerp(0.86f, 1.04f, Motion.EaseOutQuint(t));
            float alphaCurve = t < 0.16f
                ? Motion.EaseOutQuint(t / 0.16f)
                : 1f - Motion.EaseInOut(Math.Min(1f, (t - 0.16f) / 0.84f));
            byte masterA = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(245 * alphaCurve)));
            if (masterA <= 2)
            {
                if (t >= 0.95f) popup.Hide();
                return;
            }

            int canvasSz = S(112);
            var winRect = new Rectangle(
                videoBounds.X + (videoBounds.Width - canvasSz) / 2,
                videoBounds.Y + (videoBounds.Height - canvasSz) / 2,
                canvasSz,
                canvasSz);

            popup.RenderAndShow(ownerHwnd, winRect, masterA, (g, sz) =>
            {
                PaintGlyph(g, new RectangleF(0, 0, sz.Width, sz.Height), kind, scaleFactor, s);
            });
        }

        public static void PaintGlyph(Graphics g, RectangleF canvas, PlaybackGlyphKind glyphKind, float scaleFactor, float dpiScale)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float diam = 68f * dpiScale * scaleFactor;
            float cx = canvas.X + canvas.Width * 0.5f;
            float cy = canvas.Y + canvas.Height * 0.5f;
            var circle = new RectangleF(cx - diam * 0.5f, cy - diam * 0.5f, diam, diam);
            float rad = diam * 0.5f;

            Surface.DrawFeatheredShadow(g, circle, rad, 14f * dpiScale, 4f * dpiScale, 0.9f);
            Surface.DrawSmokedGlass(g, circle, rad, alpha: (byte)(Theme.Mode == ThemeMode.Oled ? 214 : 202), scale: dpiScale);

            float u = diam / 68f;
            Color iconCol = Color.FromArgb(248, 250, 250, 252);

            switch (glyphKind)
            {
                case PlaybackGlyphKind.Play:
                {
                    // Optically centered rounded play triangle
                    float ox = cx + 2.2f * u;
                    using (var path = new GraphicsPath())
                    {
                        var p1 = new PointF(ox - 8.5f * u, cy - 10.5f * u);
                        var p2 = new PointF(ox + 10.5f * u, cy);
                        var p3 = new PointF(ox - 8.5f * u, cy + 10.5f * u);
                        path.AddPolygon(new[] { p1, p2, p3 });
                        using (var pen = new Pen(iconCol, 3.2f * u) { LineJoin = LineJoin.Round })
                            g.DrawPath(pen, path);
                        g.FillPath(Theme.Brush(iconCol), path);
                    }
                    break;
                }
                case PlaybackGlyphKind.Pause:
                {
                    float bw = 5.2f * u, bh = 20f * u, gap = 6.2f * u;
                    Theme.Fill(g, new RectangleF(cx - gap * 0.5f - bw, cy - bh * 0.5f, bw, bh), iconCol, bw * 0.45f);
                    Theme.Fill(g, new RectangleF(cx + gap * 0.5f, cy - bh * 0.5f, bw, bh), iconCol, bw * 0.45f);
                    break;
                }
                case PlaybackGlyphKind.SeekForward:
                case PlaybackGlyphKind.SeekBack:
                {
                    float dir = glyphKind == PlaybackGlyphKind.SeekForward ? 1f : -1f;
                    using (var pen = new Pen(iconCol, Math.Max(2f, 2.7f * u))
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round,
                        LineJoin = LineJoin.Round,
                    })
                    {
                        float w = 7.5f * u, h = 8.5f * u;
                        float c1 = cx - dir * 5.2f * u;
                        float c2 = cx + dir * 4.8f * u;
                        g.DrawLines(pen, new[] { new PointF(c1 - dir * w * 0.5f, cy - h), new PointF(c1 + dir * w * 0.5f, cy), new PointF(c1 - dir * w * 0.5f, cy + h) });
                        g.DrawLines(pen, new[] { new PointF(c2 - dir * w * 0.5f, cy - h), new PointF(c2 + dir * w * 0.5f, cy), new PointF(c2 - dir * w * 0.5f, cy + h) });
                    }
                    break;
                }
            }
        }

        public void Dispose()
        {
            Dismiss();
            popup.Dispose();
        }
    }
}
