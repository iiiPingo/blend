using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // The window itself: no Windows title bar (Blend's top bar replaces it) while keeping the real resize edges,
    // snapping and animations, plus fullscreen, the pinned mini-player, and the two floating bars.
    sealed partial class MainForm
    {
        bool fullscreen, miniMode, beforeFullMax, beforeMiniMax, overlaysReady, modal, positionChanged, adjustingMonitor, barDocked;
        bool inSizeMove, freeResizeDrag, appliedLockVideoShape;
        Size lastLockedVideoShape;
        System.Windows.Forms.Timer shapeAnimTimer;
        Rectangle shapeAnimStart, shapeAnimEnd;
        long shapeAnimStartMs;
        const int ShapeAnimMs = 140;
        public bool? ShiftOverrideForTest { get; set; }
        Rectangle beforeFull, beforeMini;
        string lastScreenDevice;
        Point? lastMouse;
        bool cursorHidden;
        Cursor blank;
        IntPtr blankHicon;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        Size NormalMinimum => new Size(S(560), S(360));
        Size MiniMinimum => new Size(S(340), S(200));

        void PlaceWindow()
        {
            var r = st.Window;
            bool max = r.Width < 0 || r.Height < 0;
            r = new Rectangle(r.X, r.Y, Math.Abs(r.Width), Math.Abs(r.Height));
            if (r.Width >= MinimumSize.Width && r.Height >= MinimumSize.Height && Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
                if (max) WindowState = FormWindowState.Maximized;
            }
            else
            {
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size(S(1100), S(680));
            }
        }

        SideButtonFilter sideFilter;

        // Mouse 4 / 5 with a shortcut run it; with none they fall through (hold for 2x)
        bool HandleSideButton(Keys key) => !closing && !modal && !PopupMenu.IsOpen && HandleKey(key);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (sideFilter == null) Application.AddMessageFilter(sideFilter = new SideButtonFilter(this, HandleSideButton));
            ApplyScale(Dpi.ForWindow(Handle));
            Theme.ApplyTitleBar(Handle);
            Native.SetProp(Handle, Native.MainProp, (IntPtr)1);
            Native.FrameChanged(Handle);   // drop the Windows title bar right away
            lastScreenDevice = Screen.FromHandle(Handle).DeviceName;
        }

        void ApplyScale(float newScale)
        {
            if (newScale <= 0.25f || Math.Abs(s - newScale) < 0.001f) return;
            s = newScale;
            MinimumSize = miniMode ? MiniMinimum : NormalMinimum;
            bar?.SetScale(s);
            LayoutDockedBar();
            top?.SetScale(s);
            emptyView?.SetScale(s);
            setup?.SetScale(s);
            toast?.SetScale(s);
            skipToast?.SetScale(s);
            streamToast?.SetScale(s);
            volumeHud?.SetScale(s);
            playbackGlyph?.SetScale(s);
            cropOverlay?.SetScale(s);
            ApplyIcon();
        }

        void ApplyIcon()
        {
            var next = Logo.CloneAppIcon();
            if (next == null) return;
            var old = ownedIcon;
            ownedIcon = next;
            Icon = next;
            if (old != null) { try { old.Dispose(); } catch { } }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            overlaysReady = true;
            if (st.KeepOnTop) SetPin(true, st.Mini, true);
            LayoutOverlays();
            UpdateBars(Now);
            ticker.Start();
            StartAsync();
        }

        // WinForms sizes a window from its client area; ours has frame on the sides and bottom only
        protected override Size SizeFromClientSize(Size clientSize)
        {
            if (fullscreen) return clientSize;
            int fx = IsHandleCreated ? Native.FrameXForDpi(Handle) : Native.FrameX;
            int fy = IsHandleCreated ? Native.FrameYForDpi(Handle) : Native.FrameY;
            return new Size(clientSize.Width + 2 * fx, clientSize.Height + fy);
        }

        // After minimize or maximize, WinForms re-applies the old size with a title bar's height added (it doesn't ask
        // SizeFromClientSize there), so the window would grow every time. Windows has already put it back correctly.
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (positionChanged && WindowState == FormWindowState.Normal && (specified & BoundsSpecified.Size) != 0 && Native.GetWindowRect(Handle, out var now))
            {
                width = now.Right - now.Left;
                height = now.Bottom - now.Top;
            }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        // ---------------------------------------------------------------- window messages
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ThumbButtons.CreatedMessage && PlayerFactory == null)
            {
                // the taskbar button exists, or Explorer restarted: (re)add Previous, Play/Pause, Next and progress
                (thumbs ?? (thumbs = new ThumbButtons(Handle))).Create(ThumbNow(), ProgressNow());
            }
            else if (m.Msg == 0x0111 /* WM_COMMAND */ && (m.WParam.ToInt64() >> 16 & 0xFFFF) == ThumbButtons.Clicked)
            {
                OnThumbClick((int)(m.WParam.ToInt64() & 0xFFFF));
                return;
            }
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                float oldScale = s;
                float newScale = Dpi.FromMessage(m.WParam);
                var suggested = Dpi.SuggestedRect(m.LParam);
                var oldScreen = Screen.FromControl(this);
                var newScreen = Screen.FromRectangle(suggested);
                ApplyScale(newScale);
                if (fullscreen)
                {
                    beforeFull = WindowFit.RescaleRect(beforeFull, oldScreen.WorkingArea, newScreen.WorkingArea, oldScale, newScale, NormalMinimum);
                    var b = newScreen.Bounds;
                    adjustingMonitor = true;
                    try { Native.SetWindowPos(Handle, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, 0x0014); }
                    finally { adjustingMonitor = false; }
                    lastScreenDevice = newScreen.DeviceName;
                }
                else
                {
                    var target = suggested;
                    if (st.LockVideoShape && WindowState == FormWindowState.Normal && !IsWindowSnapped())
                    {
                        var shape = CurrentVideoShape();
                        if (shape.Width > 1 && shape.Height > 1)
                        {
                            var minWin = miniMode ? MiniMinimum : NormalMinimum;
                            var maxClient = miniMode ? new Size(newScreen.WorkingArea.Width / 2, newScreen.WorkingArea.Height / 2) : ClientOf(newScreen.WorkingArea.Size, newScale);
                            var c = WindowFit.Scale(shape, ClientOf(suggested.Size, newScale), ClientOf(minWin, newScale), maxClient);
                            var w = WindowOf(c, newScale);
                            target = new Rectangle(suggested.X, suggested.Y, w.Width, w.Height);
                        }
                    }
                    adjustingMonitor = true;
                    try { Native.SetWindowPos(Handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, 0x0014); }
                    finally { adjustingMonitor = false; }
                    lastScreenDevice = newScreen.DeviceName;
                }
                topWin?.ApplyEdge();
                barWin?.ApplyEdge();
                LayoutOverlays();
                bars?.Refit(video.Width, video.Height);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == Native.WM_ENTERSIZEMOVE)
            {
                inSizeMove = true;
                freeResizeDrag = false;
                StopShapeAnim();
            }
            else if (m.Msg == Native.WM_EXITSIZEMOVE)
            {
                inSizeMove = false;
                freeResizeDrag = false;
            }
            else if (m.Msg == Native.WM_SIZING && m.LParam != IntPtr.Zero)
            {
                try
                {
                    bool shift = ShiftOverrideForTest ?? Native.IsShiftDown();
                    if (shift) freeResizeDrag = true;
                    if (!freeResizeDrag && ShouldLockShape())
                    {
                        var shape = CurrentVideoShape();
                        var rect = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                        var proposed = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
                        int fx = Native.FrameXForDpi(Handle);
                        int fy = Native.FrameYForDpi(Handle);
                        var wa = Screen.FromHandle(Handle).WorkingArea;
                        var minWin = miniMode ? MiniMinimum : NormalMinimum;
                        var locked = WindowFit.ConstrainResize(proposed, Bounds, (int)m.WParam, shape, new Size(2 * fx, fy), minWin, wa);
                        rect.Left = locked.Left;
                        rect.Top = locked.Top;
                        rect.Right = locked.Right;
                        rect.Bottom = locked.Bottom;
                        Marshal.StructureToPtr(rect, m.LParam, false);
                        m.Result = (IntPtr)1;
                        return;
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
            if (m.Msg == Native.WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                if (fullscreen) { m.Result = IntPtr.Zero; return; }        // the client area is the whole window
                var before = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                base.WndProc(ref m);                                       // Windows' frame on every side...
                var after = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                // ...then give the title bar's space back to the video (maximized windows hang over the screen by a frame)
                int fy = Native.FrameYForDpi(Handle);
                after.Top = before.Top + (Native.IsZoomed(Handle) ? fy : 0);
                Marshal.StructureToPtr(after, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == Native.WM_WINDOWPOSCHANGED)
            {
                bool was = positionChanged;
                positionChanged = true;
                try { base.WndProc(ref m); } finally { positionChanged = was; }
                return;
            }
            if (m.Msg == Native.WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if ((int)m.Result == Native.HTCLIENT && !fullscreen && !Native.IsZoomed(Handle))
                {
                    var p = PointToClient(Native.LParamPoint(m.LParam));
                    if (p.Y >= 0 && p.Y < S(6))
                        m.Result = (IntPtr)(p.X < S(8) ? Native.HTTOPLEFT : p.X >= ClientSize.Width - S(8) ? Native.HTTOPRIGHT : Native.HTTOP);
                }
                return;
            }
            if (m.Msg == Native.WM_COPYDATA)
            {
                string path = Native.ReadOpen(m.LParam);
                if (path != null)
                {
                    m.Result = (IntPtr)1;
                    BeginInvoke((Action)(() =>
                    {
                        if (Native.IsIconic(Handle)) Native.ShowWindow(Handle, 9);   // SW_RESTORE
                        Activate();
                        Open(path);
                    }));
                    return;
                }
            }
            else if (m.Msg == Native.WM_EXIT && Native.WM_EXIT != 0)
            {
                forceExitFromCommand = true;
                BeginInvoke((Action)Close);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            bars?.Refit(video.Width, video.Height);
            if (top == null) return;
            bool max = WindowState == FormWindowState.Maximized;
            if (top.Maximized != max) { top.Maximized = max; top.Invalidate(); }
            if (emptyView != null) emptyView.Maximized = max;
            LayoutOverlays();
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (!adjustingMonitor && IsHandleCreated && WindowState != FormWindowState.Minimized)
            {
                var cur = Screen.FromHandle(Handle);
                if (!string.Equals(cur.DeviceName, lastScreenDevice, StringComparison.OrdinalIgnoreCase))
                {
                    lastScreenDevice = cur.DeviceName;
                    float monScale = Dpi.ForWindow(Handle);
                    if (Math.Abs(monScale - s) >= 0.001f) ApplyScale(monScale);
                    if (fullscreen && Bounds != cur.Bounds)
                    {
                        adjustingMonitor = true;
                        try { Native.SetWindowPos(Handle, IntPtr.Zero, cur.Bounds.X, cur.Bounds.Y, cur.Bounds.Width, cur.Bounds.Height, 0x0014); }
                        finally { adjustingMonitor = false; }
                    }
                    topWin?.ApplyEdge();
                    barWin?.ApplyEdge();
                }
            }
            LayoutOverlays();
        }

        // ---------------------------------------------------------------- fullscreen, maximize
        void ToggleFullscreen()
        {
            StopShapeAnim();
            PopupMenu.CloseCurrent();
            if (!fullscreen)
            {
                var screen = Screen.FromControl(this).Bounds;
                beforeFullMax = WindowState == FormWindowState.Maximized;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                beforeFull = Bounds;
                fullscreen = true;
                MaximumSize = Size.Empty;
                Theme.WindowEdge(Handle, true);
                Native.FrameChanged(Handle);
                Bounds = screen;
            }
            else
            {
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                fullscreen = false;
                Theme.WindowEdge(Handle, false);
                Native.FrameChanged(Handle);
                Bounds = beforeFull;
                if (beforeFullMax) WindowState = FormWindowState.Maximized;
            }
            bar.Fullscreen = top.Fullscreen = fullscreen;
            if (emptyView != null) emptyView.Fullscreen = fullscreen;
            if (IsHandleCreated) lastScreenDevice = Screen.FromHandle(Handle).DeviceName;
            bar.Calm(); top.Calm();
            LayoutOverlays();
            if (!liveCrop && bars != null && bars.On)
            {
                if (bars.Current.HasValue) bars.Refit(video.Width, video.Height);
                else _ = bars.ApplyForCurrentAsync(video.Width, video.Height);
            }
        }

        void ToggleMaximize()
        {
            StopShapeAnim();
            if (fullscreen) { ToggleFullscreen(); return; }
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        // ---------------------------------------------------------------- video-shape window lock
        public Size CurrentVideoShape()
        {
            if (player?.State.HasFile != true) return Size.Empty;
            int pw = Int(player.Get("video-params/w"));
            int ph = Int(player.Get("video-params/h"));
            bool hasStored = pw > 1 && ph > 1;
            bool hasDisplay = player.State.VideoW > 1 && player.State.VideoH > 1;
            if (!hasStored && !hasDisplay) return Size.Empty;
            var frame = FramePixels();
            CropRect? activeCrop = bars != null && bars.On ? bars.Current : null;
            return WindowFit.DisplayedShape(frame.Width, frame.Height, activeCrop, Rotation);
        }

        bool IsWindowSnapped()
        {
            if (miniMode || fullscreen || WindowState != FormWindowState.Normal || !IsHandleCreated) return false;
            var wa = Screen.FromHandle(Handle).WorkingArea;
            return WindowFit.IsSnapped(Bounds, wa, Native.FrameXForDpi(Handle), Native.FrameYForDpi(Handle));
        }

        bool ShouldLockShape()
        {
            if (!st.LockVideoShape || fullscreen || WindowState != FormWindowState.Normal || IsWindowSnapped()) return false;
            var shape = CurrentVideoShape();
            return shape.Width > 1 && shape.Height > 1;
        }

        void ToggleLockVideoShape()
        {
            st.LockVideoShape = !st.LockVideoShape;
            appliedLockVideoShape = st.LockVideoShape;
            SaveSoon();
            if (st.LockVideoShape) SyncVideoShape(true);
            else StopShapeAnim();
            ShowToast(st.LockVideoShape ? "Locked window to video shape" : "Free window resize");
        }

        void SyncVideoShape(bool force = false)
        {
            if (closing || player?.State.HasFile != true)
            {
                lastLockedVideoShape = Size.Empty;
                StopShapeAnim();
                return;
            }
            var shape = CurrentVideoShape();
            if (shape.Width <= 1 || shape.Height <= 1) return;
            bool changed = force || lastLockedVideoShape.IsEmpty || !WindowFit.SameAspect(lastLockedVideoShape, shape);
            if (!changed) return;
            lastLockedVideoShape = shape;

            if (!ShouldLockShape() || inSizeMove || cropMode || !IsHandleCreated || !Visible) return;
            if (WindowFit.SameAspect(ClientOf(Bounds.Size), shape)) return;

            var wa = Screen.FromHandle(Handle).WorkingArea;
            var minClient = ClientOf(miniMode ? MiniMinimum : NormalMinimum);
            var maxClient = miniMode ? new Size(wa.Width / 2, wa.Height / 2) : ClientOf(wa.Size);
            var targetClient = WindowFit.Scale(shape, ClientOf(Bounds.Size), minClient, maxClient);
            var targetWin = WindowOf(targetClient);
            var targetRect = WindowFit.Anchor(Bounds, targetWin, wa, miniMode);
            if (targetRect == Bounds) return;
            StartShapeAnim(targetRect);
        }

        void StartShapeAnim(Rectangle target)
        {
            StopShapeAnim();
            shapeAnimStart = Bounds;
            shapeAnimEnd = target;
            shapeAnimStartMs = Now;
            if (shapeAnimTimer == null)
            {
                shapeAnimTimer = new System.Windows.Forms.Timer { Interval = 16 };
                shapeAnimTimer.Tick += (o, e) => Log.Safe(StepShapeAnim);
            }
            shapeAnimTimer.Start();
        }

        void StepShapeAnim()
        {
            if (closing || !IsHandleCreated || inSizeMove || fullscreen || WindowState != FormWindowState.Normal)
            {
                StopShapeAnim();
                return;
            }
            double t = (Now - shapeAnimStartMs) / (double)ShapeAnimMs;
            if (t >= 1)
            {
                StopShapeAnim();
                Native.SetWindowPos(Handle, IntPtr.Zero, shapeAnimEnd.X, shapeAnimEnd.Y, shapeAnimEnd.Width, shapeAnimEnd.Height, 0x0014);
                return;
            }
            var r = WindowFit.LerpRect(shapeAnimStart, shapeAnimEnd, t);
            Native.SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x0014);
        }

        void StopShapeAnim()
        {
            shapeAnimTimer?.Stop();
        }

        // ---------------------------------------------------------------- Pin: keep on top, or the small mini-player
        // restoring: Blend is opening as the mini-player it was closed as, so its saved size comes back exactly
        void SetPin(bool pinned, bool mini, bool restoring = false)
        {
            StopShapeAnim();
            mini &= pinned;
            if (fullscreen && mini != miniMode) ToggleFullscreen();
            if (mini && !miniMode)
            {
                // the shape on screen right now (a maximized window: the picture it shows)
                var shape = ClientSize;
                beforeMiniMax = WindowState == FormWindowState.Maximized;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                beforeMini = Bounds;
                miniMode = true;
                MinimumSize = MiniMinimum;
                Bounds = MiniTarget(beforeMini, shape, restoring);
            }
            else if (!mini && miniMode)
            {
                var shape = ClientSize;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                var currentMini = Bounds;
                st.MiniWindow = currentMini;
                miniMode = false;
                MinimumSize = NormalMinimum;
                Bounds = beforeMiniMax ? beforeMini : FullTarget(beforeMini, currentMini, shape);
                if (beforeMiniMax) WindowState = FormWindowState.Maximized;
            }
            TopMost = pinned;
            st.KeepOnTop = pinned;
            st.Mini = mini;
            top.Pinned = pinned;
            top.Mini = miniMode;
            if (emptyView != null) emptyView.Mini = miniMode;
            top.Calm();
            LayoutOverlays();
            SaveSoon();
        }

        Size ClientOf(Size window, float scale = 0)
        {
            int fx = scale > 0 ? Native.FrameXForDpi((uint)Math.Round(scale * 96)) : (IsHandleCreated ? Native.FrameXForDpi(Handle) : Native.FrameX);
            int fy = scale > 0 ? Native.FrameYForDpi((uint)Math.Round(scale * 96)) : (IsHandleCreated ? Native.FrameYForDpi(Handle) : Native.FrameY);
            return new Size(Math.Max(1, window.Width - 2 * fx), Math.Max(1, window.Height - fy));
        }

        Size WindowOf(Size client, float scale = 0)
        {
            int fx = scale > 0 ? Native.FrameXForDpi((uint)Math.Round(scale * 96)) : (IsHandleCreated ? Native.FrameXForDpi(Handle) : Native.FrameX);
            int fy = scale > 0 ? Native.FrameYForDpi((uint)Math.Round(scale * 96)) : (IsHandleCreated ? Native.FrameYForDpi(Handle) : Native.FrameY);
            return new Size(client.Width + 2 * fx, client.Height + fy);
        }

        // where the mini-player goes: stays in place when PinStayInPlace is on, else last saved mini spot / bottom-right corner
        Rectangle MiniTarget(Rectangle from, Size shape, bool restoring)
        {
            var r = st.MiniWindow;
            bool known = r.Width >= MiniMinimum.Width && r.Height >= MiniMinimum.Height && Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r));
            bool stay = !restoring && st.PinStayInPlace;
            var wa = Screen.FromRectangle(!stay && known ? r : from).WorkingArea;
            float ms = Dpi.ForRect(wa);
            int SM(float v) => (int)Math.Round(v * ms);
            var minWin = new Size(SM(340), SM(200));
            if (known && (restoring || (!stay && WindowFit.SameAspect(ClientOf(r.Size, ms), shape)))) return r;
            int w0 = Math.Min(SM(480), wa.Width / 2);
            var want = known ? ClientOf(r.Size, ms) : new Size(w0, w0 * 9 / 16);
            var size = WindowOf(WindowFit.Scale(shape, want, ClientOf(minWin, ms), new Size(wa.Width / 2, wa.Height / 2)), ms);
            if (stay) return WindowFit.StayInPlace(from, size, wa);
            var at = known ? r : new Rectangle(wa.Right - SM(12) - 1, wa.Bottom - SM(12) - 1, 1, 1);
            return WindowFit.Anchor(at, size, wa, true);
        }

        // back to full size: the size from before, in the mini-player's shape now; stays at currentMini when PinStayInPlace is on
        Rectangle FullTarget(Rectangle before, Rectangle currentMini, Size shape)
        {
            var wa = Screen.FromRectangle(st.PinStayInPlace ? currentMini : before).WorkingArea;
            float fs = Dpi.ForRect(wa);
            var minWin = new Size((int)Math.Round(560 * fs), (int)Math.Round(360 * fs));
            Size size = WindowFit.SameAspect(ClientOf(before.Size, fs), shape)
                ? before.Size
                : WindowOf(WindowFit.Scale(shape, ClientOf(before.Size, fs), ClientOf(minWin, fs), ClientOf(wa.Size, fs)), fs);
            if (st.PinStayInPlace) return WindowFit.StayInPlace(currentMini, size, wa);
            if (size == before.Size) return before;
            return WindowFit.Anchor(before, size, wa, false);
        }

        // the full-size window is what gets remembered, never fullscreen or the mini-player
        void SaveWindow()
        {
            var normal = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            bool max = WindowState == FormWindowState.Maximized;
            if (fullscreen) { normal = beforeFull; max = beforeFullMax; }
            if (miniMode) { st.MiniWindow = normal; normal = beforeMini; max = beforeMiniMax; }
            st.Window = max ? new Rectangle(normal.X, normal.Y, -normal.Width, -normal.Height) : normal;
        }

        // ---------------------------------------------------------------- the floating bars
        // where the bars sit over a client area (screen or picture coordinates; also used by the tests)
        public static void OverlayLayout(Rectangle area, float s, out Rectangle topRect, out Rectangle bottomRect)
        {
            int S_(float v) => (int)Math.Round(v * s);
            topRect = new Rectangle(area.X, area.Y, area.Width, S_(TopBar.BarHeight));
            int margin = area.Width < S_(600) ? S_(8) : S_(14);
            int w = Math.Min(area.Width - 2 * margin, S_(BottomBar.MaxWidth)), h = S_(BottomBar.BarHeight);
            bottomRect = new Rectangle(area.X + (area.Width - w) / 2, area.Bottom - h - margin, w, h);
        }

        bool BottomBarShown => barDocked ? (dockBar != null && dockBar.Visible) : barWin.Wanted;

        Rectangle BarScreenBounds => barDocked && bar != null && bar.IsHandleCreated
            ? bar.RectangleToScreen(bar.ClientRectangle)
            : barWin.Bounds;

        Rectangle DockStripScreenBounds => barDocked && dockBar != null && dockBar.IsHandleCreated
            ? dockBar.RectangleToScreen(dockBar.ClientRectangle)
            : barWin.Bounds;

        void LayoutDockedBar()
        {
            if (!barDocked || bar == null || bar.IsDisposed || dockBar == null || dockBar.IsDisposed) return;
            int h = S(BottomBar.BarHeight);
            int wantH = h + 1;
            if (dockBar.Height != wantH) dockBar.Height = wantH;
            int w = Math.Min(dockBar.ClientSize.Width, S(BottomBar.MaxWidth));
            int x = Math.Max(0, (dockBar.ClientSize.Width - w) / 2);
            var target = new Rectangle(x, 1, Math.Max(1, w), h);
            if (bar.Bounds != target) bar.Bounds = target;
        }

        void SyncBarHost()
        {
            if (bar == null || barWin == null || dockBar == null || closing) return;
            bool wantDock = st.ScreenShareProgressBar;
            if (wantDock != barDocked)
            {
                bar.Calm();
                barDocked = wantDock;
                if (barDocked)
                {
                    barWin.SetShown(this, false, true);
                    barWin.DetachContent();
                    bar.Dock = DockStyle.None;
                    if (!dockBar.Controls.Contains(bar)) dockBar.Controls.Add(bar);
                    dockBar.BackColor = Theme.Bar;
                    dockBar.SendToBack();
                    dockBar.Height = S(BottomBar.BarHeight) + 1;
                    dockBar.Visible = !setupShowing;
                    LayoutDockedBar();
                    bar.Visible = true;
                    bar.Invalidate();
                }
                else
                {
                    dockBar.Visible = false;
                    if (dockBar.Controls.Contains(bar)) dockBar.Controls.Remove(bar);
                    barWin.AttachContent();
                    LayoutOverlays();
                    UpdateBars(Now);
                }
                FollowQueueButton();
                bars?.Refit(video.Width, video.Height);
            }
            else if (barDocked)
            {
                bool showDock = !setupShowing;
                if (dockBar.Visible != showDock) dockBar.Visible = showDock;
                LayoutDockedBar();
            }
        }

        void LayoutOverlays()
        {
            if (!overlaysReady || closing || WindowState == FormWindowState.Minimized) return;
            var screenClient = RectangleToScreen(ClientRectangle);
            OverlayLayout(screenClient, s, out var t, out var b);
            bool barMoved = !barDocked && barWin.Bounds != b;
            if (barDocked) OverlayWindow.Arrange(screenClient, (topWin, t));
            else OverlayWindow.Arrange(screenClient, (topWin, t), (barWin, b));
            if (topProgressWin != null && !topProgressWin.IsDisposed)
            {
                var stripRect = new Rectangle(t.X, t.Y, t.Width, Math.Max(2, S(2)));
                if (topProgressWin.Bounds != stripRect) topProgressWin.Bounds = stripRect;
            }
            if (!barDocked)
            {
                if (barMoved) FollowQueueButton();
            }
            else
            {
                LayoutDockedBar();
                FollowQueueButton();
            }
            if (cropMode && cropOverlay != null && cropOverlay.Visible && !cropOverlay.TryMove(video.RectangleToScreen(video.ClientRectangle)))
            {
                ConfigureCropOverlay();
                RaiseBarsAboveCrop();
            }
            if (editMode && audioDrawer != null && !audioDrawer.IsClosingOrDisposed && audioDrawer.Visible)
                audioDrawer.Reposition(BarScreenBounds, animateHeight: false);
        }

        void UpdateBars(long now)
        {
            if (!overlaysReady || closing) return;
            var mouse = CursorSource();
            bool over = OverBlend(mouse);
            var menu = PopupMenu.CurrentAny;
            bool drawerShown = editMode && audioDrawer != null && !audioDrawer.IsClosingOrDisposed && audioDrawer.Visible;
            bool onDrawer = drawerShown && audioDrawer.Bounds.Contains(mouse);
            var see = new BarSight
            {
                Over = over || onDrawer,
                Moved = lastMouse.HasValue && mouse != lastMouse.Value,     // the first look is not a movement
                OnBar = onDrawer || (over && (BottomBarShown && DockStripScreenBounds.Contains(mouse) || topWin.Wanted && topWin.Bounds.Contains(mouse))),
                Dragging = bar.Dragging || (drawerShown && audioDrawer.Dragging),
                // the queue (with its dropdown) and the editor's Sections list hold the bars up for as long as they are open, wherever the mouse is
                Menu = drawerShown || (menu != null && (menu is QueuePopup || menu is PartsPopup || over || menu.Bounds.Contains(mouse))),
            };
            lastMouse = mouse;
            bool show = autoHide.Visible(now, see) && !modal && WindowState != FormWindowState.Minimized;
            if (cropMode)
            {
                // cropping: the top bar stays away from the frame's top handles; the bottom bar only comes up
                // when the mouse goes down to it (never while the frame is being dragged)
                bool near = over && mouse.Y >= BarScreenBounds.Top - S(28);
                bool low = !(cropOverlay?.Dragging ?? false) && (near || bar.Dragging || see.Menu);
                SetBars(false, low && !modal);
                HideCursor(false);
                return;
            }
            SetBars(show, show && !setupShowing);
            // the pointer leaves with the bars, paused or playing (stays visible when cropping)
            HideCursor(!show && over && !setupShowing && !modal && !cropMode && menu == null);
        }

        void SetBars(bool topOn, bool bottomOn, bool instant = false)
        {
            if (!topOn && topWin.Wanted) top.Calm();
            topWin.SetShown(this, topOn, instant);
            SyncTopProgressStrip();
            if (barDocked)
            {
                if (barWin.Wanted) barWin.SetShown(this, false, true);
            }
            else
            {
                if (!bottomOn && barWin.Wanted) bar.Calm();
                barWin.SetShown(this, bottomOn, instant);
            }
            if ((topOn || bottomOn) && cropMode) RaiseBarsAboveCrop();
        }

        // is the mouse on Blend itself (not on another window lying over it)
        bool OverBlend(Point screen)
        {
            if (!Bounds.Contains(screen)) return false;
            IntPtr root = Native.GetAncestor(Native.WindowFromPoint(screen), 2 /* GA_ROOT */);
            return root == Handle || (topWin.IsHandleCreated && root == topWin.Handle) || (barWin.IsHandleCreated && root == barWin.Handle)
                || (skipToast.IsHandleCreated && root == skipToast.Handle) || (cropOverlay != null && cropOverlay.IsHandleCreated && root == cropOverlay.Handle);
        }

        void HideCursor(bool hide)
        {
            if (hide == cursorHidden) return;
            cursorHidden = hide;
            if (hide && blank == null)
            {
                using (var bmp = new Bitmap(32, 32))
                {
                    blankHicon = bmp.GetHicon();
                    blank = new Cursor(blankHicon);
                }
            }
            video.Cursor = hide ? blank : Cursors.Default;
        }

        void DisposeBlankCursor()
        {
            if (video != null && !video.IsDisposed) video.Cursor = Cursors.Default;
            blank?.Dispose();
            blank = null;
            if (blankHicon != IntPtr.Zero) { DestroyIcon(blankHicon); blankHicon = IntPtr.Zero; }
        }

        // run a dialog with the bars out of its way
        T WithDialog<T>(Func<T> show)
        {
            PopupMenu.CloseCurrent();
            gestures.Cancel();
            modal = true;
            if (overlaysReady) SetBars(false, false, true);
            HideCursor(false);
            try { return show(); }
            finally { modal = false; autoHide.Clear(); lastMouse = null; }     // moving around in the dialog is not moving over the video
        }

        // ---------------------------------------------------------------- settings
        void ShowSettings() => ShowSettings(null);

        void ShowSettings(string initialPage)
        {
            using (var f = new SettingsForm(s, st, FileAssoc.IsRegistered, on =>
            {
                FileAssoc.Choose(st, Application.ExecutablePath, on);
                if (on) FileAssoc.OpenDefaultApps();
            }, ApplySettings, ApplyPicture, ApplyAudioFx))
            {
                f.Anime = aniSkip;
                f.Trackers = trackers;
                f.HookPicker = HookPicker;
                f.TorrServerReady = () => tools.TorrServerReady;
                f.RemoveTorrServer = () => { StopTorrEngineForSettings(); return tools.RemoveTorrServer(); };
                f.PrepareForRestart = StopTorrEngineForSettings;
                f.OfferUpdate(foundUpdate);
                f.AnimeChanged = () => { var ps = player?.State; if (ps?.HasFile == true) { aniSkipStartedPath = null; StartAniSkipLookup(ps.Path, ps.Duration); } };
                if (!string.IsNullOrEmpty(initialPage)) f.Page = initialPage;
                if (miniMode) f.StartPosition = FormStartPosition.CenterScreen;   // a small corner window is no anchor
                f.TopMost = TopMost;
                WithDialog(() => f.ShowDialog(this));
            }
        }

        static string Look => Theme.ModeName(Theme.Mode) + Theme.Hex(Theme.Accent);

        // what the bar offers and how long the bars linger
        void ApplyBarSettings()
        {
            bar.ShowSkip = st.ShowSkip;
            bar.ShowAnime4K = st.ShowAnime4K;
            bar.ShowAnime4KOnBar = st.ShowAnime4KOnBar;
            bar.ShowCompare = st.ShowCompare;
            bar.ShowBarsButton = st.ShowBarsButton;
            top.ShowEdit = st.ShowEdit;
            top.Invalidate();
            bar.ShowQueue = st.ShowQueue;
            bar.ShowCopy = st.ShowCopy;
            bar.ShowSpeed = st.ShowSpeed;
            bar.ChapterTicks = st.ChapterTicks;
            bar.ShowSeekPreview = st.SeekPreview;
            bar.SnapKeyframes = st.SnapKeyframes;
            bar.WheelStep = st.ScrollStep;
            bar.Shortcuts = st.Shortcuts;
            autoHide.IdleMs = (long)Math.Round(st.HideDelay * 1000);
            SyncBarHost();
            bar.Invalidate();
        }

        string appliedPicture;
        string appliedAudioFx;

        void ApplyPicture()
        {
            if (player == null) return;
            appliedPicture = PictureAdjust.Signature(st);
            PictureAdjust.Apply(player, st);
        }

        void ApplyAudioFx()
        {
            if (player == null) return;
            appliedAudioFx = AudioFx.Signature(st);
            AudioFx.Apply(player, st);
        }

        // something changed in Settings: apply it live
        void ApplySettings()
        {
            Motion.SmoothUi = st.SmoothUi;
            AniSkipService.TitleLanguage = st.AnimeTitle;
            // encrypted DNS: a changed choice also restarts the Sources browser, which reads its DNS setting at start (not in tests)
            if (PlayerFactory == null && Doh.Apply(st)) DisposeSources();
            if (Look != appliedLook)
            {
                appliedLook = Look;
                BackColor = Theme.Bg;
                Theme.ApplyTitleBar(Handle);
                if (fullscreen) Theme.WindowEdge(Handle, true);
                setup.BackColor = Theme.Bg;
                setup.Invalidate();
                emptyView.BackColor = Theme.Bg;
                emptyView.Invalidate();
                topWin.Retheme();
                barWin.Retheme();
                dockBar.BackColor = Theme.Bar;
                dockBar.Invalidate();
                bar.Invalidate();
                if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed) audioDrawer.Retheme();
                ApplyIcon();
            }
            zoom.StepPercent = st.ZoomStep;
            gestures.HoldEnabled = st.Hold2x;
            toast.HoldSeconds = skipToast.HoldSeconds = volumeHud.HoldSeconds = st.OsdSeconds;
            if (emptyView.ShowStream != st.Streaming) { emptyView.ShowStream = st.Streaming; emptyView.Invalidate(); }
            if (emptyView.ShowRecentlyPlayed != st.ShowRecentlyPlayed || emptyView.ShowRecentlyPlayedThumbs != st.ShowRecentlyPlayedThumbs)
                RefreshEmptyRecent();
            if (torrEngine != null && torrEngine.IsRunning)
                _ = torrEngine.UpdateCacheSizeAsync(st.StreamCacheMb);
            if (IsStream && player != null)
                ApplyMpvStreamOptions(true);
            ApplyBarSettings();
            if (player == null) return;
            Subtitles.Apply(player, st.Subs);
            // only a changed preference re-picks tracks: other settings never undo a pick made in the popups
            if (TrackPrefs != appliedTracks)
            {
                appliedTracks = TrackPrefs;
                Languages.Apply(player, st.Watch, st.AudioLang, st.SubLang);
                if (player.State.HasFile) ApplyTrackPreference();
            }
            if (anime != null && anime.Mode != st.Anime4K) SetAnime4K(st.Anime4K);
            if (bars != null && bars.On != st.BlackBars) SetBlackBars(st.BlackBars);
            if (st.SmoothMotion != appliedSmoothMotion) { appliedSmoothMotion = st.SmoothMotion; SmoothMotion.Apply(player, st.SmoothMotion); }
            if (AudioFx.Signature(st) != appliedAudioFx) ApplyAudioFx();
            if (PictureAdjust.Signature(st) != appliedPicture) ApplyPicture();
            if (st.LockVideoShape != appliedLockVideoShape)
            {
                appliedLockVideoShape = st.LockVideoShape;
                if (st.LockVideoShape) SyncVideoShape(true);
                else StopShapeAnim();
            }
            if (!st.SeekPreview) CancelSeekThumbs();
            else if (player.State.HasFile && !seekThumbs.IsReadyFor(player.State.Path)) StartSeekThumbs(player.State.Path, player.State.Duration);
            ((MalTracker)trackers.Get("mal")).ClientId = st.MalClientId;
            if (!WantsIdentity) CancelAniSkip();
            else if (player.State.HasFile && (aniSkipStartedPath != player.State.Path || st.AniSkip && onlineSkipsPath != player.State.Path)) StartAniSkipLookup(player.State.Path, player.State.Duration);
            discordRpc?.SetClientId(st.DiscordClientId);
            discordRpc?.SetEnabled(st.DiscordRpc);
            thumbs?.Update(ThumbNow());
            thumbs?.UpdateProgress(ProgressNow());
        }

        // ---------------------------------------------------------------- taskbar preview buttons
        ThumbButtons thumbs;
        string thumbKey;
        bool thumbPrev, thumbNext;

        public ThumbState ThumbStateForTest => ThumbNow();
        public TaskbarProgressState TaskbarProgressForTest => ProgressNow();

        TaskbarProgressState ProgressNow()
        {
            var ps = player?.State;
            if (ps == null) return TaskbarProgressState.Compute(st.ShowTaskbarProgress, false, true, 0, 0);
            bool has, paused; double pos, dur;
            lock (ps) { has = ps.HasFile; paused = ps.Paused || ps.Eof; pos = ps.Position; dur = ps.Duration; }
            return TaskbarProgressState.Compute(st.ShowTaskbarProgress, has, paused, pos, dur);
        }

        ThumbState ThumbNow()
        {
            var ps = player?.State;
            bool has = ps != null && ps.HasFile;
            // the neighbours are looked up once per file and queue change, not on every state tick
            string key = has ? QueueCur + "|" + queue.Version + "|" + queue.Repeat : "";
            if (key != thumbKey) { thumbKey = key; thumbPrev = has && StepTarget(-1) != null; thumbNext = has && StepTarget(+1) != null; }
            return new ThumbState { On = st.TaskbarButtons, Playing = has && ps.Playing, Prev = thumbPrev, Next = thumbNext };
        }

        void OnThumbClick(int id)
        {
            if (player == null) return;
            if (!st.TaskbarButtons) { Log.Note("taskbar buttons: click ignored, they are off in settings"); return; }
            if (id == ThumbButtons.PlayId) TogglePause();
            else if (player.State.HasFile && (id == ThumbButtons.PrevId || id == ThumbButtons.NextId)) Step(id == ThumbButtons.NextId ? 1 : -1);
        }
    }
}
