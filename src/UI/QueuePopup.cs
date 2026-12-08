using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Floating Dark/OLED "Up next" queue popup: shows folder siblings + queued videos with 16:9 thumbnails,
    // episode badges, durations, click-to-play, remove, and Auto-play next toggle.
    sealed class QueuePopup : Form, IBlendPopup
    {
        public struct HeaderRects
        {
            public Rectangle Title, Count, AutoPlay, AutoLabel;
            public RectangleF AutoPill;
            public Rectangle Order, Rename, Undo, Shuffle, Repeat, Clear;      // Rename and Undo are empty while hidden
        }

        public struct RowRects
        {
            public Rectangle Row, Thumb, Badge, Title, Sub, Del;
            public bool HasCheck;
            public PointF CheckCenter;
        }

        const TextFormatFlags MeasureFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        float s;
        readonly UpNextQueue queue;
        readonly Func<bool> getAutoPlay;
        readonly Action toggleAutoPlay;
        readonly HintWindow hint;
        readonly SmoothScroller sc;
        Font fTitle, fBody, fSmall, fBadge, fIcon;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly Dictionary<string, string> hitPaths = new Dictionary<string, string>();

        Control ownerCtrl;
        string triggerId, hover, pressedKey, pressedPath;
        float autoPlayT = -1f;
        float hoverRowY, hoverRowAlpha;
        Rectangle anchor;
        Point restLoc;
        bool opensAbove;
        const int SlidePx = 11;
        readonly PopupChrome chrome = new PopupChrome();
        bool closing, allowDeactivateClose = true;
        PopupMenu subMenu;                      // the Order dropdown or the "Mark as unwatched" menu, while up
        string dismissedSub;                    // the sub menu a click just put away, so that click doesn't reopen it
        readonly Stopwatch sinceDismissed = new Stopwatch();
        bool swallowOrderClick;
        int rowsHeld;                           // rows the popup is tall enough for; it never shrinks while open

        internal Func<Point> CursorSource = () => Cursor.Position;
        internal Func<IntPtr> ForegroundSource = Native.GetForegroundWindow;

        public enum FocusLoss { Stay, TakeBack, Close }

        // Where focus went decides: still on the popup or its dropdown it stays; on another part of Blend while the
        // pointer is still on the popup it takes focus back; anywhere else was a click outside, so it closes.
        public static FocusLoss OnFocusLost(bool onPopup, bool onBlend, bool pointerOnPopup) =>
            onPopup ? FocusLoss.Stay : onBlend && pointerOnPopup ? FocusLoss.TakeBack : FocusLoss.Close;

        public PopupMenu SubMenuForTest => subMenu;
        bool SubMenuOpen => subMenu != null && !subMenu.IsDisposed;

        public string ShuffleShortcut, RepeatShortcut;
        public event Action<string> PlayVideo, RemoveVideo, MarkUnwatched;
        public event Action<QueueOrder> OrderChanged;
        public event Action ShuffleToggled, RepeatCycled, ClearQueue, RenameRequested, UndoRequested;
        public Func<string> RenameFolder;       // the local folder Rename works on; null or empty hides it (streams)
        public string UndoStorePath = Paths.RenameUndo;
        bool showRename, showUndo;
        public bool RenameVisible => showRename;
        public bool UndoVisible => showUndo;
        readonly Dictionary<string, float> pillHover = new Dictionary<string, float>();
        readonly Dictionary<string, float> pillPress = new Dictionary<string, float>();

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
            hint = new HintWindow(scale);

            sc = new SmoothScroller(this, () => ContentH - ListRect().Height) { S = v => S(v) };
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
            hint.SetScale(s);
            ResizeForItems();
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        int PopupWidth => S(436);
        int HeaderH => S(76);
        int RowH => S(60);
        int ContentH => Math.Max(1, queue.Items.Count) * RowH;
        Rectangle ListRect() => new Rectangle(S(8), HeaderH + S(4), Width - S(16), Math.Max(RowH, Height - HeaderH - S(10)));

        public Control OwnerCtrl => ownerCtrl;
        public string TriggerId => triggerId;
        public bool IsClosingOrDisposed => closing || IsDisposed;
        public IReadOnlyDictionary<string, Rectangle> Hits { get { BuildHits(); return hits; } }
        public IReadOnlyDictionary<string, string> HitPaths { get { BuildHits(); return hitPaths; } }
        public int ScrollValue => sc.Value;
        public Rectangle ListAreaForTest => ListRect();
        public void DisableAutoCloseForTest() => allowDeactivateClose = false;
        public void Wheel(int delta) => sc.Wheel(delta, S(64));
        public void HoverKeyForTest(string key) { hover = key; AnimateRowHover(key); Invalidate(); }
        public float HoverRowYForTest => hoverRowY;
        public float HoverRowAlphaForTest => hoverRowAlpha;
        public SmoothScroller ScrollerForTest => sc;
        public void ScrollToForTest(int value) { sc.JumpTo(value); Invalidate(); }

        int MeasureTextW(string text, Font font) =>
            string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, font, Size.Empty, MeasureFlags).Width;

        public HeaderRects ComputeHeaderLayout()
        {
            int padX = S(14);
            int rightMargin = S(12);
            int pillW = S(34), pillH = S(18);
            int autoLabelW = MeasureTextW("Auto-play", fSmall) + S(2);
            int autoW = Math.Min(Math.Max(S(72), autoLabelW + pillW + S(20)), Math.Max(S(72), Width - padX * 2));
            var autoRect = new Rectangle(Width - rightMargin - autoW, S(8), autoW, S(26));
            var autoPill = new RectangleF(autoRect.Right - S(6) - pillW, autoRect.Y + (autoRect.Height - pillH) / 2f, pillW, pillH);
            int labelRight = (int)Math.Floor(autoPill.Left) - S(6);
            var autoLabel = new Rectangle(autoRect.X + S(6), autoRect.Y, Math.Max(0, labelRight - (autoRect.X + S(6))), autoRect.Height);

            int availLeft = Math.Max(0, autoRect.Left - S(8) - padX);
            int titleW = Math.Min(MeasureTextW("Up next", fTitle) + S(2), availLeft);
            var titleRect = new Rectangle(padX, S(9), titleW, S(24));

            int countX = titleRect.Right + S(8);
            int countW = Math.Max(0, autoRect.Left - S(8) - countX);
            var countRect = new Rectangle(countX, S(9), countW, S(24));

            // Row 2: Order dropdown on left; Shuffle, Repeat, Clear on right
            int row2Y = S(40), row2H = S(26);
            int clearW = MeasureTextW("Clear", fSmall) + S(18);
            var clearRect = new Rectangle(Width - rightMargin - clearW, row2Y, clearW, row2H);
            int iconW = S(28);
            var repeatRect = new Rectangle(clearRect.Left - S(6) - iconW, row2Y, iconW, row2H);
            var shuffleRect = new Rectangle(repeatRect.Left - S(4) - iconW, row2Y, iconW, row2H);

            // Undo sits left of Rename, so Rename never moves when Undo comes and goes
            int left = shuffleRect.Left;
            Rectangle renameRect = Rectangle.Empty, undoRect = Rectangle.Empty;
            if (showRename)
            {
                int w = MeasureTextW("Rename", fSmall) + S(20);
                renameRect = new Rectangle(left - S(8) - w, row2Y, w, row2H);
                left = renameRect.Left;
            }
            if (showUndo)
            {
                int w = MeasureTextW("Undo", fSmall) + S(20);
                undoRect = new Rectangle(left - S(4) - w, row2Y, w, row2H);
                left = undoRect.Left;
            }

            int maxOrderW = Math.Max(S(64), left - S(8) - padX);
            int wantOrderW = MeasureTextW(OrderCaption(maxOrderW), fSmall) + S(28);
            var orderRect = new Rectangle(padX, row2Y, Math.Min(wantOrderW, maxOrderW), row2H);

            return new HeaderRects
            {
                Title = titleRect,
                Count = countRect,
                AutoPlay = autoRect,
                AutoLabel = autoLabel,
                AutoPill = autoPill,
                Order = orderRect,
                Rename = renameRect,
                Undo = undoRect,
                Shuffle = shuffleRect,
                Repeat = repeatRect,
                Clear = clearRect,
            };
        }

        // "Order: X", or just "X" when Rename and Undo leave too little room for the whole thing
        string OrderCaption(int width)
        {
            string name = QueueMeta.OrderShort(queue.Order);
            return MeasureTextW("Order: " + name, fSmall) + S(28) <= width ? "Order: " + name : name;
        }

        public void RefreshRenameState()
        {
            string folder = RenameFolder?.Invoke();
            showRename = !string.IsNullOrEmpty(folder);
            showUndo = showRename && string.Equals(EpisodeRename.UndoFolder(UndoStorePath), AnimeFolderStore.Norm(folder), StringComparison.OrdinalIgnoreCase);
        }

        public RowRects ComputeRowLayout(Rectangle row, QueueItem it)
        {
            var thumbR = new Rectangle(row.X + S(10), row.Y + (row.Height - S(45)) / 2, S(80), S(45));
            var delR = new Rectangle(row.Right - S(30), row.Y + (row.Height - S(24)) / 2, S(24), S(24));
            int tx = thumbR.Right + S(10);
            int rightLimit = delR.Left - S(4);
            bool hasCheck = it != null && it.Watched;
            PointF checkCenter = PointF.Empty;
            if (hasCheck)
            {
                checkCenter = new PointF(rightLimit - S(10), row.Y + row.Height / 2f);
                rightLimit -= S(22);
            }
            rightLimit = Math.Max(tx, rightLimit);

            Rectangle badgeR = Rectangle.Empty;
            int titleX = tx;
            if (it != null && !string.IsNullOrEmpty(it.Badge))
            {
                int rawBadgeW = MeasureTextW(it.Badge, fBadge) + S(12);
                int maxBadgeW = Math.Max(0, rightLimit - tx - S(24));
                int badgeW = Math.Min(rawBadgeW, maxBadgeW);
                if (badgeW >= S(16))
                {
                    badgeR = new Rectangle(tx, row.Y + S(10), badgeW, S(18));
                    titleX = badgeR.Right + S(6);
                }
            }
            var titleR = new Rectangle(titleX, row.Y + S(8), Math.Max(0, rightLimit - titleX), S(22));
            var subR = new Rectangle(tx, row.Y + S(31), Math.Max(0, rightLimit - tx), S(18));
            return new RowRects
            {
                Row = row,
                Thumb = thumbR,
                Badge = badgeR,
                Title = titleR,
                Sub = subR,
                Del = delR,
                HasCheck = hasCheck,
                CheckCenter = checkCenter,
            };
        }

        public void ResizeForItems()
        {
            // removing or clearing keeps the height: shrinking from the bottom would pull the popup out from under the mouse
            int visible = Math.Max(1, Math.Min(6, queue.Items.Count));
            rowsHeld = Visible ? Math.Max(rowsHeld, visible) : visible;
            ClientSize = new Size(PopupWidth, HeaderH + rowsHeld * RowH + S(12));
            sc.Fit();
            if (!anchor.IsEmpty) Place();
        }

        public void ScrollToCurrent()
        {
            int idx = queue.Items.FindIndex(x => x.IsCurrent);
            var lr = ListRect();
            if (idx < 0 || ContentH <= lr.Height) { sc.JumpTo(0); return; }
            int rowTop = idx * RowH;
            int maxScroll = Math.Max(0, ContentH - lr.Height);
            int target = rowTop - Math.Max(0, (lr.Height - RowH) / 2);
            target = Math.Max(0, Math.Min(maxScroll, target));
            if (rowTop < target) target = rowTop;
            if (rowTop + RowH > target + lr.Height) target = Math.Max(0, rowTop + RowH - lr.Height);
            sc.JumpTo(target);
        }

        public void RefreshView()
        {
            if (IsDisposed || closing) return;
            Invalidate();
        }

        // another video started while the popup is up: move the highlight, and the list only if it has to
        public void CurrentChanged()
        {
            if (IsDisposed || closing) return;
            RefreshRenameState();
            ResizeForItems();
            int idx = queue.Items.FindIndex(x => x.IsCurrent);
            if (idx >= 0 && (idx * RowH < sc.Value || (idx + 1) * RowH > sc.Value + ListRect().Height)) ScrollToCurrent();
            BuildHits();
            Invalidate();
        }

        // the window changed shape under the popup: stay on the queue button
        public void Follow(Rectangle anchorScreen)
        {
            if (IsDisposed || closing || anchorScreen.IsEmpty || anchorScreen == anchor) return;
            anchor = anchorScreen;
            SetScale(Dpi.ForRect(anchor));
            Place();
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
            SyncChrome();            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        public void OpenAt(Control owner, Rectangle anchorClient, string trigger = "queue")
        {
            PopupMenu.RegisterOpen(this);
            ownerCtrl = owner;
            triggerId = trigger;
            anchor = owner != null ? owner.RectangleToScreen(anchorClient) : anchorClient;
            SetScale(Dpi.ForRect(anchor));
            RefreshRenameState();
            ResizeForItems();
            ScrollToCurrent();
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
            restLoc = new Point(x, y);
            Location = restLoc;
        }

        public void ClosePopup()
        {
            if (closing || IsDisposed) return;
            closing = true;
            hint.Cancel();
            if (SubMenuOpen) subMenu.CloseMenu();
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

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // look once Windows has settled on the next window
            if (allowDeactivateClose && !closing && IsHandleCreated) BeginInvoke((Action)(() => CheckFocus(false)));
        }

        void CheckFocus(bool afterSubMenu)
        {
            if (closing || IsDisposed || SubMenuOpen) return;
            var next = FocusLoss.Stay;
            if (allowDeactivateClose)
            {
                IntPtr fg = ForegroundSource();
                bool onBlend = fg == IntPtr.Zero;
                if (!onBlend)
                {
                    Native.GetWindowThreadProcessId(fg, out int pid);
                    using (var me = Process.GetCurrentProcess()) onBlend = pid == me.Id;
                }
                next = OnFocusLost(IsHandleCreated && fg == Handle, onBlend, Bounds.Contains(CursorSource()));
            }
            if (next == FocusLoss.Close) { ClosePopup(); return; }
            if (next == FocusLoss.TakeBack || afterSubMenu) { Activate(); Focus(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { ClosePopup(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void BuildHits()
        {
            hits.Clear();
            hitPaths.Clear();
            var hdr = ComputeHeaderLayout();
            hits["autoplay"] = hdr.AutoPlay;
            hits["order"] = hdr.Order;
            if (!hdr.Rename.IsEmpty) hits["rename"] = hdr.Rename;
            if (!hdr.Undo.IsEmpty) hits["undo"] = hdr.Undo;
            hits["shuffle"] = hdr.Shuffle;
            hits["repeat"] = hdr.Repeat;
            hits["clear"] = hdr.Clear;
            var lr = ListRect();
            int barPad = ContentH > lr.Height ? S(10) : 0;
            int y = lr.Y - sc.Value;
            for (int i = 0; i < queue.Items.Count; i++)
            {
                var row = new Rectangle(lr.X, y, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y - RowH && row.Top <= lr.Bottom + RowH)
                {
                    string path = queue.Items[i].Path;
                    var del = new Rectangle(row.Right - S(30), row.Y + (row.Height - S(24)) / 2, S(24), S(24));
                    string dk = "del:" + i;
                    string pk = "play:" + i;
                    hits[dk] = del;
                    hits[pk] = new Rectangle(row.X, row.Y, del.Left - S(4) - row.X, row.Height);
                    hitPaths[dk] = path;
                    hitPaths[pk] = path;
                }
                y += RowH;
            }
        }

        static readonly string[] HeaderHitKeys = { "autoplay", "order", "rename", "undo", "shuffle", "repeat", "clear" };

        string HitAt(Point p, bool rebuild = true)
        {
            if (rebuild || hits.Count == 0) BuildHits();
            foreach (var hk in HeaderHitKeys)
                if (hits.TryGetValue(hk, out var hr) && hr.Contains(p)) return hk;
            var lr = ListRect();
            if (!lr.Contains(p)) return null;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("del:") && kv.Value.Contains(p)) return kv.Key;
            foreach (var kv in hits)
                if (kv.Key.StartsWith("play:") && kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        string Tip(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key == "autoplay") return "Auto-play next video";
            if (key == "order") return "Watch order: " + QueueMeta.OrderLabel(queue.Order);
            if (key == "rename") return "Rename the episodes in this folder";
            if (key == "undo") return "Undo the last rename";
            if (key == "shuffle")
            {
                string t = queue.Shuffle ? "Shuffle: On" : "Shuffle: Off";
                return string.IsNullOrEmpty(ShuffleShortcut) ? t : t + " (" + ShuffleShortcut + ")";
            }
            if (key == "repeat")
            {
                string t = QueueMeta.RepeatLabel(queue.Repeat);
                return string.IsNullOrEmpty(RepeatShortcut) ? t : t + " (" + RepeatShortcut + ")";
            }
            if (key == "clear") return queue.Items.Count > 0 ? "Clear queue" : "Queue is empty";
            if (key.StartsWith("del:")) return "Remove from queue";
            if (key.StartsWith("play:") && hitPaths.TryGetValue(key, out string path))
            {
                var it = queue.Items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
                string full = !string.IsNullOrEmpty(path) ? Path.GetFileName(path) : it?.Title;
                return string.IsNullOrEmpty(full) ? it?.Title : full;
            }
            return null;
        }

        void ShowOrderMenu()
        {
            if (!hits.TryGetValue("order", out var anchorRect)) anchorRect = ComputeHeaderLayout().Order;
            var items = new List<PopupItem>();
            foreach (var ord in QueueMeta.AllOrders)
            {
                var picked = ord;
                items.Add(new PopupItem
                {
                    Text = QueueMeta.OrderLabel(picked),
                    Selected = queue.Order == picked,
                    Click = () =>
                    {
                        if (OrderChanged != null) OrderChanged.Invoke(picked);
                        else queue.SetOrder(picked);
                        ScrollToCurrent();
                        Invalidate();
                    },
                });
            }
            OpenSubMenu(new PopupMenu(s, items, 7, S(220)) { SubPopup = true }, anchorRect, "queue-order");
        }

        void OpenSubMenu(PopupMenu menu, Rectangle anchorClient, string trigger)
        {
            if (SubMenuOpen) subMenu.CloseMenu();
            hint.Cancel();
            subMenu = menu;
            void OnSubDone()
            {
                if (subMenu != menu) return;
                subMenu = null;
                dismissedSub = trigger;
                sinceDismissed.Restart();
                if (closing || IsDisposed || !IsHandleCreated) return;
                Invalidate();
                BeginInvoke((Action)(() => CheckFocus(true)));
            }
            menu.MenuClosing += OnSubDone;
            menu.FormClosed += (o, e) => OnSubDone();
            menu.OpenAt(this, anchorClient, trigger);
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

        void ShowWatchedMenu(string path, Point clientLoc)
        {
            if (string.IsNullOrEmpty(path)) return;
            var it = queue.Items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (it == null || !it.Watched) return;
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
            OpenSubMenu(new PopupMenu(s, items, 4, S(180)) { SubPopup = true }, new Rectangle(clientLoc, new Size(1, 1)), "queue-ctx");
        }

        void PlayByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            hint.Cancel();
            PlayVideo?.Invoke(path);       // the popup stays up; the highlight follows once the video is loaded
            if (closing || IsDisposed) return;
            ResizeForItems();              // a video that turned out to be gone has left the list
            Invalidate();
        }

        void RemoveByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            RemoveVideo?.Invoke(path);
            ResizeForItems();
            Invalidate();
        }

        public void Press(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (key == "autoplay") { toggleAutoPlay?.Invoke(); Invalidate(); return; }
            if (key == "order") { if (SubMenuOpen) subMenu.CloseMenu(); else ShowOrderMenu(); return; }
            if (key == "rename" || key == "undo")
            {
                if (key == "rename" ? !showRename : !showUndo) return;
                hint.Cancel();
                if (key == "rename") RenameRequested?.Invoke();
                else UndoRequested?.Invoke();
                if (closing || IsDisposed) return;
                RefreshRenameState();
                Invalidate();
                return;
            }
            if (key == "shuffle")
            {
                if (ShuffleToggled != null) ShuffleToggled.Invoke();
                else queue.SetShuffle(!queue.Shuffle);
                ScrollToCurrent();
                Invalidate();
                return;
            }
            if (key == "repeat")
            {
                if (RepeatCycled != null) RepeatCycled.Invoke();
                else queue.CycleRepeat();
                Invalidate();
                return;
            }
            if (key == "clear")
            {
                if (queue.Items.Count == 0) return;
                if (ClearQueue != null) ClearQueue.Invoke();
                else queue.Clear();
                ResizeForItems();
                Invalidate();
                return;
            }
            if (key.StartsWith("del:"))
            {
                string p = ResolveHitPath(key, 4);
                RemoveByPath(p);
                return;
            }
            if (key.StartsWith("play:"))
            {
                string p = ResolveHitPath(key, 5);
                PlayByPath(p);
            }
        }

        string ResolveHitPath(string key, int prefixLen)
        {
            if (hitPaths.TryGetValue(key, out string p)) return p;
            if (int.TryParse(key.Substring(prefixLen), out int idx) && idx >= 0 && idx < queue.Items.Count)
                return queue.Items[idx].Path;
            return null;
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

            // Header (dynamically measured so title, count, and controls never overlap)
            var hdr = ComputeHeaderLayout();
            TextRenderer.DrawText(g, "Up next", fTitle, hdr.Title, Theme.Text, Ux.L);
            string countText = queue.Items.Count + (queue.Items.Count == 1 ? " video" : " videos");
            if (hdr.Count.Width > 0)
                TextRenderer.DrawText(g, countText, fSmall, hdr.Count, Theme.Dim, Ux.L);

            var ar = hdr.AutoPlay;
            bool autoOn = getAutoPlay?.Invoke() ?? true;
            if (hover == "autoplay") Theme.Fill(g, ar, Theme.CardHi, S(7));
            if (hdr.AutoLabel.Width > 0)
                TextRenderer.DrawText(g, "Auto-play", fSmall, hdr.AutoLabel, Theme.Sub, Ux.R);
            var pill = hdr.AutoPill;
            float targetAuto = autoOn ? 1f : 0f;
            if (autoPlayT < 0f) autoPlayT = targetAuto;
            else if (Math.Abs(autoPlayT - targetAuto) > 0.001f)
                Motion.To(this, "auto", autoPlayT, targetAuto, Motion.PopupMs, v => { autoPlayT = v; Invalidate(); }, Motion.EaseInOut);
            float pillRad = pill.Height / 2f;
            if (autoPlayT < 0.999f) Theme.Stroke(g, pill, Theme.Sub, pillRad, Math.Max(1, s));
            if (autoPlayT > 0.001f)
            {
                if (autoPlayT >= 0.999f) Theme.FillAccent(g, pill, pillRad, topHighlight: true);
                else Theme.FillGradient(g, pill, Color.FromArgb((int)Math.Round(255 * autoPlayT), Theme.AccentTop), Color.FromArgb((int)Math.Round(255 * autoPlayT), Theme.AccentBottom), pillRad);
            }
            float d = Motion.Lerp(S(10), S(12), autoPlayT);
            float kx = Motion.Lerp(pill.X + S(4), pill.Right - S(3) - d, autoPlayT);
            g.FillEllipse(Theme.Brush(Motion.Lerp(Theme.Sub, Theme.Ink, autoPlayT)), kx, pill.Y + (pill.Height - d) / 2f, d, d);

            // Row 2: Order dropdown, Shuffle, Repeat, Clear
            var or = hdr.Order;
            bool orderHot = hover == "order";
            Theme.Fill(g, or, orderHot ? Theme.CardHi : Theme.Card, S(6));
            Theme.Stroke(g, or, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(6), Math.Max(1, s));
            int chevW = S(16);
            string orderText = OrderCaption(or.Width);
            var orderTextR = new Rectangle(or.X + S(8), or.Y, Math.Max(0, or.Width - S(12) - chevW), or.Height);
            TextRenderer.DrawText(g, orderText, fSmall, orderTextR, queue.Shuffle ? Theme.Dim : Theme.Text, Ux.L);
            Theme.Glyph(g, Theme.GChevronDown, fIcon, new Rectangle(or.Right - chevW - S(4), or.Y, chevW, or.Height), Theme.Sub);

            if (!hdr.Rename.IsEmpty) DrawPill(g, hdr.Rename, "rename", "Rename", false);
            if (!hdr.Undo.IsEmpty) DrawPill(g, hdr.Undo, "undo", "Undo", true);

            var shR = hdr.Shuffle;
            bool shOn = queue.Shuffle, shHot = hover == "shuffle";
            if (shOn) Theme.Fill(g, shR, Theme.AccentSoft, S(6));
            else if (shHot) Theme.Fill(g, shR, Theme.CardHi, S(6));
            DrawShuffleIcon(g, shR, shOn ? Theme.Accent : shHot ? Theme.Text : Theme.Sub);

            var rpR = hdr.Repeat;
            bool rpOn = queue.Repeat != RepeatMode.Off, rpHot = hover == "repeat";
            if (rpOn) Theme.Fill(g, rpR, Theme.AccentSoft, S(6));
            else if (rpHot) Theme.Fill(g, rpR, Theme.CardHi, S(6));
            DrawRepeatIcon(g, rpR, rpOn ? Theme.Accent : rpHot ? Theme.Text : Theme.Sub, queue.Repeat == RepeatMode.One);

            var clR = hdr.Clear;
            bool canClear = queue.Items.Count > 0;
            bool clHot = canClear && hover == "clear";
            if (clHot) Theme.Fill(g, clR, Theme.CardHi, S(6));
            TextRenderer.DrawText(g, "Clear", fSmall, clR, !canClear ? Theme.Dim : clHot ? Theme.Text : Theme.Sub, Ux.C);

            using (var sep = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border))
                g.DrawLine(sep, S(10), HeaderH, Width - S(10), HeaderH);

            var lr = ListRect();
            if (queue.Items.Count == 0)
            {
                TextRenderer.DrawText(g, "No upcoming videos.", fBody, lr, Theme.Dim, Ux.C);
                Surface.DrawSpecularRim(g, surface, S(10), Theme.GlassRimTop, Theme.GlassRimBottom, Math.Max(1f, s));
                return;
            }

            g.SetClip(lr);
            int barPad = ContentH > lr.Height ? S(10) : 0;
            int y = lr.Y - sc.Value;
            // Draw base row cards first, then smooth following hover highlight
            for (int i = 0; i < queue.Items.Count; i++)
            {
                var it = queue.Items[i];
                var row = new Rectangle(lr.X, y, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y && row.Top <= lr.Bottom)
                {
                    Theme.Fill(g, row, it.IsCurrent ? Theme.MenuHi : Color.FromArgb(150, Theme.CardSoft), S(7));
                }
                y += RowH;
            }
            if (hoverRowAlpha > 0.01f)
            {
                var hr = new RectangleF(lr.X, lr.Y + hoverRowY - sc.Value, lr.Width - barPad, RowH - S(4));
                int a = (int)Math.Round(255 * hoverRowAlpha);
                Theme.Fill(g, hr, Color.FromArgb(a, Theme.CardHi), S(7));
                Surface.DrawSpecularRim(g, hr, S(7), Color.FromArgb((int)Math.Round(46 * hoverRowAlpha), 255, 255, 255), Color.FromArgb((int)Math.Round(10 * hoverRowAlpha), 255, 255, 255), Math.Max(1f, 0.9f * s));
            }
            y = lr.Y - sc.Value;
            for (int i = 0; i < queue.Items.Count; i++)
            {
                var it = queue.Items[i];
                var row = new Rectangle(lr.X, y, lr.Width - barPad, RowH - S(4));
                if (row.Bottom >= lr.Y && row.Top <= lr.Bottom)
                {
                    var rl = ComputeRowLayout(row, it);
                    if (it.IsCurrent)
                    {
                        Theme.FillGradient(g, row, Color.FromArgb(46, Theme.Accent), Color.FromArgb(16, Theme.Accent), S(7));
                        Theme.DrawTopHighlight(g, row, S(7));
                        Theme.FillAccent(g, new RectangleF(row.X + S(3), row.Y + S(10), S(3), row.Height - S(20)), S(1.5f), topHighlight: false);
                        Theme.Stroke(g, row, Color.FromArgb(120, Theme.Accent), S(7), Math.Max(1, s));
                    }

                    // 16:9 thumbnail box
                    var thumbR = rl.Thumb;
                    using (var clipPath = Theme.Round(thumbR, S(5)))
                    {
                        if (it.Thumbnail != null)
                        {
                            var state = g.Save();
                            g.SetClip(clipPath, CombineMode.Intersect);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(it.Thumbnail, thumbR);
                            if (it.Watched && !it.IsCurrent)
                                using (var dim = new SolidBrush(Color.FromArgb(80, 0, 0, 0))) g.FillRectangle(dim, thumbR);
                            g.Restore(state);
                        }
                        else
                        {
                            Theme.Fill(g, thumbR, Theme.Card, S(5));
                            Theme.Glyph(g, Theme.GPlay, fIcon, thumbR, it.IsCurrent ? Theme.Accent : Theme.Dim);
                        }
                    }
                    Theme.Stroke(g, thumbR, Theme.Border, S(5), Math.Max(1, s));

                    if (rl.HasCheck)
                    {
                        float cx = rl.CheckCenter.X, cy = rl.CheckCenter.Y;
                        using (var pen = new Pen(Theme.Accent, Math.Max(1.6f, s * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(pen, new[] { new PointF(cx - S(4.0f), cy + S(0.4f)), new PointF(cx - S(1.1f), cy + S(3.2f)), new PointF(cx + S(4.2f), cy - S(2.8f)) });
                    }
                    if (!rl.Badge.IsEmpty)
                    {
                        Theme.Fill(g, rl.Badge, Theme.AccentSoft, S(4));
                        TextRenderer.DrawText(g, it.Badge, fBadge, rl.Badge, it.Watched && !it.IsCurrent ? Theme.Sub : Theme.Accent, Ux.C);
                    }
                    if (rl.Title.Width > 0)
                        MixedText.Draw(g, it.Title, fBody, rl.Title, it.IsCurrent ? Theme.Accent : it.Watched ? Theme.Sub : Theme.Text);

                    string sub = it.IsCurrent ? "Playing now" : it.IsNextSeason ? "Next season" : "";
                    if (it.Duration > 0) sub = sub.Length > 0 ? sub + " · " + BottomBar.Time(it.Duration) : BottomBar.Time(it.Duration);
                    if (sub.Length > 0 && rl.Sub.Width > 0)
                        TextRenderer.DrawText(g, sub, fSmall, rl.Sub, Theme.Dim, Ux.L);

                    var dr = rl.Del;
                    bool dHot = hover == "del:" + i;
                    if (dHot) Theme.Fill(g, dr, Color.FromArgb(60, Theme.Red), S(5));
                    TextRenderer.DrawText(g, "×", fBody, dr, dHot ? Theme.Red : Theme.Dim, Ux.C);
                }
                y += RowH;
            }
            sc.DrawBar(g);
            g.ResetClip();

            Surface.DrawSpecularRim(g, surface, S(10), Theme.GlassRimTop, Theme.GlassRimBottom, Math.Max(1f, s));
        }

        static float Amount(Dictionary<string, float> map, string key) => map.TryGetValue(key, out float v) ? v : 0f;

        void AnimatePill(Dictionary<string, float> map, string key, float to, double ms)
        {
            if (key != "rename" && key != "undo") return;
            string track = (map == pillHover ? "pillh:" : "pillp:") + key;
            Motion.To(this, track, Amount(map, key), to, ms, v => { map[key] = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
        }

        // rounded pill with a 1px edge and a soft top highlight; the accent one stands out (Undo)
        void DrawPill(Graphics g, Rectangle box, string key, string text, bool accent)
        {
            float h = Motion.Clamp01(Amount(pillHover, key)), p = Motion.Clamp01(Amount(pillPress, key));
            var r = new RectangleF(box.X + 0.5f, box.Y + 0.5f + p * Math.Max(1f, s), box.Width - 1f, box.Height - 1f - p * Math.Max(1f, s));
            float rad = r.Height / 2f;
            Theme.Fill(g, r, Motion.Lerp(Motion.Lerp(Theme.Card, Theme.CardHi, h), Theme.CardPress, p), rad);
            if (accent) Theme.Fill(g, r, Color.FromArgb((int)Math.Round(38 + 34 * h), Theme.Accent), rad);
            Theme.DrawTopHighlight(g, r, rad);
            Color edge = accent ? Color.FromArgb((int)Math.Round(140 + 80 * h), Theme.Accent) : Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            Theme.Stroke(g, r, edge, rad, Math.Max(1, s));
            var textR = new Rectangle(box.X, box.Y + (int)Math.Round(p * s), box.Width, box.Height);
            TextRenderer.DrawText(g, text, fSmall, textR, accent ? Motion.Lerp(Theme.Accent, Theme.Text, 0.35f + 0.65f * h) : Motion.Lerp(Theme.Sub, Theme.Text, h), Ux.C);
        }

        // a coordinate that puts a stroke of this width squarely on the pixel grid
        static float Snap(float v, float width) => (int)Math.Round(width) % 2 == 1 ? (float)Math.Floor(v) + 0.5f : (float)Math.Round(v);

        static Pen IconPen(Color c, float width) => new Pen(c, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

        void DrawShuffleIcon(Graphics g, Rectangle box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, w = 1.4f * s;
            float l = cx - 7f * s, r = cx + 7f * s, top = Snap(cy - 3.4f * s, w), bottom = Snap(cy + 3.4f * s, w);
            float inX = l + 2.6f * s, outX = r - 3.6f * s, mid = (inX + outX) / 2f, head = 2.5f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = IconPen(c, w))
            using (var path = new GraphicsPath())
            {
                foreach (var way in new[] { new[] { top, bottom }, new[] { bottom, top } })
                {
                    float from = way[0], to = way[1];
                    path.StartFigure();
                    path.AddLine(l, from, inX, from);
                    path.AddBezier(inX, from, mid, from, mid, to, outX, to);
                    path.AddLine(outX, to, r, to);
                    path.StartFigure();
                    path.AddLines(new[] { new PointF(r - head, to - head), new PointF(r, to), new PointF(r - head, to + head) });
                }
                g.DrawPath(pen, path);
            }
            g.Restore(state);
        }

        void DrawRepeatIcon(Graphics g, Rectangle box, Color c, bool one)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, w = 1.4f * s;
            float l = Snap(cx - 6.5f * s, w), r = Snap(cx + 6.5f * s, w), top = Snap(cy - 4.2f * s, w), bottom = Snap(cy + 4.2f * s, w);
            float d = 6f * s, head = 2.4f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = IconPen(c, w))
            using (var path = new GraphicsPath())
            {
                // up the left side and along the top, to the right
                path.AddLine(l, cy + 0.6f * s, l, top + d / 2f);
                path.AddArc(l, top, d, d, 180, 90);
                path.AddLine(l + d / 2f, top, r, top);
                path.StartFigure();
                path.AddLines(new[] { new PointF(r - head, top - head), new PointF(r, top), new PointF(r - head, top + head) });
                // down the right side and along the bottom, back to the left
                path.StartFigure();
                path.AddLine(r, cy - 0.6f * s, r, bottom - d / 2f);
                path.AddArc(r - d, bottom - d, d, d, 0, 90);
                path.AddLine(r - d / 2f, bottom, l, bottom);
                path.StartFigure();
                path.AddLines(new[] { new PointF(l + head, bottom - head), new PointF(l, bottom), new PointF(l + head, bottom + head) });
                g.DrawPath(pen, path);
            }
            if (one)
            {
                // "1" as two strokes on the same pixel grid, so it stays sharp at every scale
                float ow = 1.35f * s, x = Snap(cx + 0.4f * s, ow), y0 = cy - 2.3f * s, y1 = cy + 2.3f * s;
                using (var pen = IconPen(c, ow))
                    g.DrawLines(pen, new[] { new PointF(x - 1.5f * s, y0 + 1.2f * s), new PointF(x, y0), new PointF(x, y1) });
            }
            g.Restore(state);
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); hint.Cancel(); sc.Wheel(e.Delta, S(64)); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            hint.Cancel();
            if (sc.MouseDown(e)) return;
            pressedKey = HitAt(e.Location, rebuild: hits.Count == 0);
            pressedPath = pressedKey != null && hitPaths.TryGetValue(pressedKey, out string p) ? p : null;
            if (e.Button == MouseButtons.Left) AnimatePill(pillPress, pressedKey, 1f, Motion.PressMs);
            // a press on Order while its dropdown is up only puts the dropdown away (focus loss may have done so already)
            swallowOrderClick = pressedKey == "order" &&
                (SubMenuOpen || dismissedSub == "queue-order" && sinceDismissed.ElapsedMilliseconds < 280);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) { hint.Cancel(); return; }
            string h = HitAt(e.Location);
            if (h != hover)
            {
                AnimatePill(pillHover, hover, 0f, Motion.HoverMs);
                AnimatePill(pillHover, h, 1f, Motion.HoverMs);
                hover = h;
                AnimateRowHover(h);
                Cursor = h != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
                if (h != null && hits.TryGetValue(h, out var hr))
                {
                    var tipRect = HeaderHitKeys.Contains(h) ? hr : Rectangle.Intersect(hr, ListRect());
                    if (!tipRect.IsEmpty) hint.Point(this, tipRect, Tip(h), true);
                    else hint.Cancel();
                }
                else hint.Cancel();
            }
        }

        void AnimateRowHover(string key)
        {
            int idx = -1;
            if (key != null && (key.StartsWith("play:") || key.StartsWith("del:")))
                int.TryParse(key.Substring(key.IndexOf(':') + 1), out idx);
            if (idx >= 0 && idx < queue.Items.Count)
            {
                float targetY = idx * RowH;
                if (hoverRowAlpha < 0.05f) hoverRowY = targetY;
                else Motion.SpringTo(this, "hry", hoverRowY, targetY, v => { hoverRowY = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.82f, epsilon: 0.2f, allowHidden: true);
                Motion.To(this, "hra", hoverRowAlpha, 1f, Motion.HoverMs, v => { hoverRowAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
            }
            else
            {
                Motion.To(this, "hra", hoverRowAlpha, 0f, Motion.HoverMs, v => { hoverRowAlpha = v; Invalidate(); }, Motion.EaseOut, allowHidden: true);
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sc.MouseUp(e)) return;
            AnimatePill(pillPress, pressedKey, 0f, Motion.PressMs);
            string pKey = pressedKey;
            string pPath = pressedPath;
            pressedKey = null;
            pressedPath = null;
            string h = HitAt(e.Location, rebuild: false);
            if (e.Button == MouseButtons.Right && h != null && (h.StartsWith("play:") || h.StartsWith("del:")))
            {
                string rp = hitPaths.TryGetValue(h, out string path) ? path : null;
                ShowWatchedMenu(rp, e.Location);
                return;
            }
            if (e.Button == MouseButtons.Left && pKey != null && h == pKey)
            {
                if (pKey == "order" && swallowOrderClick) { swallowOrderClick = false; dismissedSub = null; if (SubMenuOpen) subMenu.CloseMenu(); return; }
                if (HeaderHitKeys.Contains(pKey)) { Press(pKey); return; }
                if (pKey.StartsWith("del:")) { RemoveByPath(pPath); return; }
                if (pKey.StartsWith("play:")) { PlayByPath(pPath); return; }
            }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hint.Cancel(); if (hover != null) { AnimatePill(pillHover, hover, 0f, Motion.HoverMs); hover = null; AnimateRowHover(null); Invalidate(); } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); sc.Dispose(); chrome.Dispose(); hint.Dispose(); fTitle.Dispose(); fBody.Dispose(); fSmall.Dispose(); fBadge.Dispose(); fIcon.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
