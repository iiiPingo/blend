using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // The crop frame over the video in the editor: a per-pixel alpha layered window lying exactly on the video area.
    // Outside the frame is dimmed; drag a corner or an edge to resize it, the inside to move it; the pill bar picks
    // an aspect (Free, 16:9, 9:16, 4:3, 1:1), matches the black bars, resets or closes. The frame is held as a
    // fraction of the picture shown (letterboxing taken off), so a resize of the window, or mpv settling on a new
    // layout, moves it with the picture. The live size is in real pixels of the export.
    sealed class CropOverlay : Form
    {
        float s;
        readonly Dictionary<string, Rectangle> pillHits = new Dictionary<string, Rectangle>();

        CropHandle hoverHandle = CropHandle.None, dragHandle = CropHandle.None;
        string hoverPill, activePreset = "free";
        RectangleF dragStartBox, videoBox;
        RectangleF norm = EditCrop.Full;        // the frame, as a fraction of the picture as shown
        Point dragOrigin;
        int pixW = 1920, pixH = 1080;           // the picture as shown, in export pixels

        // the frame moved (final: let go, or a preset / button), as a fraction of the picture shown
        public event Action<RectangleF, bool> CropChanged;
        public event Action MatchBlackBars, ResetCrop, CloseCrop;
        public event Action<Point> MenuWanted;  // a right-click on the frame: screen point

        public CropOverlay(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { if (Math.Abs(s - scale) < 0.001f) return; s = scale; if (IsHandleCreated && Visible) RedrawLayered(); }
        public bool Dragging => dragHandle != CropHandle.None;
        public RectangleF Crop => norm;
        public CropRect PixelCrop => EditCrop.ToPixels(norm, pixW, pixH);
        public RectangleF VideoBox => videoBox;
        public RectangleF DisplayBox => EditCrop.Denormalize(norm, videoBox);
        public string ActivePreset => activePreset;
        public IReadOnlyDictionary<string, Rectangle> PillsForTest { get { LayoutPills(Width); return pillHits; } }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x80000;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED
                return cp;
            }
        }

        // screenClientRect: the video host on screen; videoDisplayRect: where the picture sits inside it;
        // pictureW x pictureH: the picture as shown, in export pixels; crop: the frame as a fraction of it
        public void Configure(Rectangle screenClientRect, RectangleF videoDisplayRect, int pictureW, int pictureH, RectangleF crop)
        {
            pixW = Math.Max(2, pictureW);
            pixH = Math.Max(2, pictureH);
            videoBox = videoDisplayRect.Width > 1 && videoDisplayRect.Height > 1 ? videoDisplayRect : new RectangleF(0, 0, screenClientRect.Width, screenClientRect.Height);
            if (!Dragging) norm = EditCrop.Clamp01(crop);
            if (Bounds != screenClientRect) Bounds = screenClientRect;
            if (IsHandleCreated && Visible) RedrawLayered();
        }

        // the window moved and kept its shape: the frame travels as drawn, with nothing to ask the player
        public bool TryMove(Rectangle screenClientRect)
        {
            if (Bounds.Size != screenClientRect.Size || Bounds.Location == screenClientRect.Location) return false;
            Location = screenClientRect.Location;
            return true;
        }

        // the picture moved inside the window (mpv's layout settled): the frame follows it
        public void SetVideoBox(RectangleF box)
        {
            if (box.Width <= 1 || box.Height <= 1 || box == videoBox) return;
            if (Dragging)
            {
                // keep the drag consistent: re-base it on the new box
                dragStartBox = EditCrop.Denormalize(EditCrop.Normalize(dragStartBox, videoBox), box);
            }
            videoBox = box;
            RedrawLayered();
        }

        public void SetPreset(string preset)
        {
            activePreset = preset ?? "free";
            norm = EditCrop.ApplyAspect(norm, activePreset, pixW, pixH);
            CropChanged?.Invoke(norm, true);
            RedrawLayered();
        }

        // from outside (undo, redo, match black bars, reset): no event
        public void SetCrop(RectangleF n)
        {
            norm = EditCrop.Clamp01(n);
            RedrawLayered();
        }

        public void ShowOverlay(Form owner)
        {
            if (Owner == null) Owner = owner;
            if (!Visible) Show(owner);
            RedrawLayered();
        }

        public void HideOverlay()
        {
            if (Dragging) { dragHandle = CropHandle.None; Capture = false; CropChanged?.Invoke(norm, true); }
            if (Visible) Hide();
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

        CropHandle HitHandleAt(Point p)
        {
            float pad = S(10);
            var r = DisplayBox;
            bool nearL = Math.Abs(p.X - r.Left) <= pad;
            bool nearR = Math.Abs(p.X - r.Right) <= pad;
            bool nearT = Math.Abs(p.Y - r.Top) <= pad;
            bool nearB = Math.Abs(p.Y - r.Bottom) <= pad;
            bool inX = p.X >= r.Left - pad && p.X <= r.Right + pad;
            bool inY = p.Y >= r.Top - pad && p.Y <= r.Bottom + pad;

            if (nearL && nearT) return CropHandle.TopLeft;
            if (nearR && nearT) return CropHandle.TopRight;
            if (nearL && nearB) return CropHandle.BottomLeft;
            if (nearR && nearB) return CropHandle.BottomRight;
            if (nearL && inY) return CropHandle.Left;
            if (nearR && inY) return CropHandle.Right;
            if (nearT && inX) return CropHandle.Top;
            if (nearB && inX) return CropHandle.Bottom;
            if (r.Contains(p)) return CropHandle.Move;
            return CropHandle.None;
        }

        // what a drag from 'from' to 'to' does with this handle (the tests drive the frame this way)
        public void DragForTest(CropHandle h, Point from, Point to)
        {
            dragHandle = h; dragStartBox = DisplayBox; dragOrigin = from;
            DragTo(to);
            dragHandle = CropHandle.None;
            CropChanged?.Invoke(norm, true);
        }

        void DragTo(Point p)
        {
            var delta = new PointF(p.X - dragOrigin.X, p.Y - dragOrigin.Y);
            // the aspect on screen matches the export picture's shape (videoBox has the picture's aspect)
            var box = EditCrop.Drag(dragStartBox, dragHandle, delta, videoBox, EditCrop.AspectRatio(activePreset));
            norm = EditCrop.Normalize(box, videoBox);
            CropChanged?.Invoke(norm, false);
            RedrawLayered();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragHandle != CropHandle.None) { DragTo(e.Location); return; }
            LayoutPills(Width);
            string hp = pillHits.FirstOrDefault(kv => kv.Value.Contains(e.Location)).Key;
            var hh = hp == null ? HitHandleAt(e.Location) : CropHandle.None;
            Cursor = hp != null ? Cursors.Hand : CursorFor(hh);
            if (hp != hoverPill || hh != hoverHandle)
            {
                hoverPill = hp;
                hoverHandle = hh;
                RedrawLayered();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { MenuWanted?.Invoke(PointToScreen(e.Location)); return; }
            if (e.Button != MouseButtons.Left) return;
            LayoutPills(Width);
            string hp = pillHits.FirstOrDefault(kv => kv.Value.Contains(e.Location)).Key;
            if (hp != null) { PressPill(hp); return; }
            var hh = HitHandleAt(e.Location);
            if (hh == CropHandle.None) return;
            dragHandle = hh;
            dragStartBox = DisplayBox;
            dragOrigin = e.Location;
            Capture = true;
            RedrawLayered();
        }

        public void PressPill(string key)
        {
            if (key.StartsWith("aspect:")) SetPreset(key.Substring(7));
            else if (key == "bars") MatchBlackBars?.Invoke();
            else if (key == "reset") { activePreset = "free"; ResetCrop?.Invoke(); }
            else if (key == "done") CloseCrop?.Invoke();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragHandle == CropHandle.None) return;
            dragHandle = CropHandle.None;
            Capture = false;
            CropChanged?.Invoke(norm, true);
            RedrawLayered();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragHandle != CropHandle.None) { dragHandle = CropHandle.None; CropChanged?.Invoke(norm, true); RedrawLayered(); }
        }

        static Cursor CursorFor(CropHandle h)
        {
            switch (h)
            {
                case CropHandle.TopLeft: case CropHandle.BottomRight: return Cursors.SizeNWSE;
                case CropHandle.TopRight: case CropHandle.BottomLeft: return Cursors.SizeNESW;
                case CropHandle.Left: case CropHandle.Right: return Cursors.SizeWE;
                case CropHandle.Top: case CropHandle.Bottom: return Cursors.SizeNS;
                case CropHandle.Move: return Cursors.SizeAll;
                default: return Cursors.Default;
            }
        }

        void LayoutPills(int width)
        {
            pillHits.Clear();
            foreach (var p in BuildPills(width, s, out _)) pillHits[p.Key] = p.Rect;
        }

        // the pill bar: centred under the top bar; in a small window the long label shortens and the gaps close up
        public static List<(string Key, string Label, Rectangle Rect)> BuildPills(int width, float s, out RectangleF strip)
        {
            int S_(float v) => (int)Math.Round(v * s);
            (string Key, string Label, int W)[] Defs(bool small) => new[]
            {
                ("aspect:free", "Free", S_(small ? 40 : 48)),
                ("aspect:16:9", "16:9", S_(small ? 40 : 48)),
                ("aspect:9:16", "9:16", S_(small ? 40 : 48)),
                ("aspect:4:3", "4:3", S_(small ? 36 : 44)),
                ("aspect:1:1", "1:1", S_(small ? 34 : 42)),
                ("bars", small ? "Bars" : "Match black bars", S_(small ? 44 : 124)),
                ("reset", "Reset", S_(small ? 46 : 56)),
                ("done", "Done", S_(small ? 46 : 56)),
            };
            int gap = S_(6), ph = S_(28);
            var defs = Defs(false);
            int total = defs.Sum(x => x.W) + gap * (defs.Length - 1) + S_(16);
            if (total > width - S_(16)) { gap = S_(3); defs = Defs(true); total = defs.Sum(x => x.W) + gap * (defs.Length - 1) + S_(12); }
            int barX = Math.Max(S_(12), (width - total) / 2), barY = S_(TopBar.BarHeight + 10);
            strip = new RectangleF(barX, barY, total, ph + S_(8));
            int px = barX + S_(8), py = barY + S_(4);
            var list = new List<(string Key, string Label, Rectangle Rect)>(defs.Length);
            foreach (var d in defs)
            {
                list.Add((d.Key, d.Label, new Rectangle(px, py, d.W, ph)));
                px += d.W + gap;
            }
            return list;
        }

        public void RedrawLayered()
        {
            if (!IsHandleCreated || !Visible || Width <= 0 || Height <= 0) return;
            using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    PaintOverlay(g, Size, s, DisplayBox, PixelCrop, activePreset, hoverPill, dragHandle != CropHandle.None, true, pillHits);
                }
                ApplyLayeredBitmap(bmp);
            }
        }

        public static void PaintOverlay(
            Graphics g,
            Size area,
            float s,
            RectangleF cropBox,
            CropRect pixelCrop,
            string activePreset,
            string hoverPill,
            bool dragging,
            bool layeredHitFill,
            Dictionary<string, Rectangle> pillsOut = null)
        {
            int S_(float v) => (int)Math.Round(v * s);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float l = Math.Max(0, cropBox.Left), t = Math.Max(0, cropBox.Top);
            float r = Math.Min(area.Width, cropBox.Right), b = Math.Min(area.Height, cropBox.Bottom);
            float w = Math.Max(4, r - l), h = Math.Max(4, b - t);

            // Darken outside the crop rectangle cleanly (top, bottom, left, right strips)
            using (var mask = new SolidBrush(Color.FromArgb(148, 0, 0, 0)))
            {
                if (t > 0) g.FillRectangle(mask, 0, 0, area.Width, t);
                if (b < area.Height) g.FillRectangle(mask, 0, b, area.Width, area.Height - b);
                if (l > 0) g.FillRectangle(mask, 0, t, l, h);
                if (r < area.Width) g.FillRectangle(mask, r, t, area.Width - r, h);
            }
            if (layeredHitFill)
                using (var hit = new SolidBrush(Color.FromArgb(2, 0, 0, 0)))
                    g.FillRectangle(hit, l, t, w, h);

            // Rule of thirds lines inside crop
            using (var grid = new Pen(Color.FromArgb(dragging ? 120 : 65, 255, 255, 255), 1))
            {
                g.DrawLine(grid, l + w / 3f, t, l + w / 3f, b);
                g.DrawLine(grid, l + 2f * w / 3f, t, l + 2f * w / 3f, b);
                g.DrawLine(grid, l, t + h / 3f, r, t + h / 3f);
                g.DrawLine(grid, l, t + 2f * h / 3f, r, t + 2f * h / 3f);
            }

            // Frame border + crisp corner L-brackets + edge midbars
            using (var pen = new Pen(Color.FromArgb(230, Theme.Text), Math.Max(1.5f, 1.5f * s)))
                g.DrawRectangle(pen, l, t, w, h);

            float arm = Math.Min(S_(18), Math.Min(w, h) * 0.3f);
            using (var cp = new Pen(Theme.Accent, Math.Max(2.5f, 3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(cp, l, t + arm, l, t); g.DrawLine(cp, l, t, l + arm, t);
                g.DrawLine(cp, r - arm, t, r, t); g.DrawLine(cp, r, t, r, t + arm);
                g.DrawLine(cp, l, b - arm, l, b); g.DrawLine(cp, l, b, l + arm, b);
                g.DrawLine(cp, r - arm, b, r, b); g.DrawLine(cp, r, b, r, b - arm);
                // edge handles: short bars at the middle of each side
                float half = Math.Min(S_(10), Math.Min(w, h) * 0.18f);
                float mx = l + w / 2f, my = t + h / 2f;
                g.DrawLine(cp, mx - half, t, mx + half, t); g.DrawLine(cp, mx - half, b, mx + half, b);
                g.DrawLine(cp, l, my - half, l, my + half); g.DrawLine(cp, r, my - half, r, my + half);
            }

            // Floating preset pill bar near top (built first so size badge avoids covering it)
            var pills = BuildPills(area.Width, s, out var strip);

            // Live pixel-size badge
            string sizeText = pixelCrop.W + "x" + pixelCrop.H;
            using (var fSize = Theme.UiSemi(9f, s))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                int tw = (int)Math.Ceiling(g.MeasureString(sizeText, fSize).Width) + S_(18);
                int bh = S_(24);
                float bx = Math.Max(S_(8), Math.Min(area.Width - tw - S_(8), l + S_(8)));
                float minTop = S_(TopBar.BarHeight + 10);
                float by = t > bh + S_(10) + minTop ? t - bh - S_(6) : Math.Max(minTop, t + S_(8));
                var badge = new RectangleF(bx, by, tw, bh);
                if (badge.IntersectsWith(strip))
                    badge = new RectangleF(bx, strip.Bottom + S_(6), tw, bh);
                Theme.Fill(g, badge, Color.FromArgb(240, Theme.Card), bh / 2f);
                Theme.Stroke(g, badge, Theme.Accent, bh / 2f, Math.Max(1, s));
                using (var tb = new SolidBrush(Theme.Text)) g.DrawString(sizeText, fSize, tb, badge, sf);
            }

            Theme.Fill(g, strip, Color.FromArgb(242, Theme.Bar), strip.Height / 2f);
            Theme.Stroke(g, strip, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, strip.Height / 2f, Math.Max(1, s));

            using (var fBtn = Theme.UiSemi(8.75f, s))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                foreach (var it in pills)
                {
                    if (pillsOut != null) pillsOut[it.Key] = it.Rect;
                    bool sel = it.Key == "aspect:" + activePreset;
                    bool done = it.Key == "done";
                    bool hot = hoverPill == it.Key;
                    Color bg = done ? (hot ? Theme.AccentHover : Theme.Accent) : sel ? Theme.AccentSoft : hot ? Theme.CardHi : Theme.Card;
                    Color fg = done ? Theme.Ink : sel ? Theme.Accent : Theme.Text;
                    Theme.Fill(g, it.Rect, bg, it.Rect.Height / 2f);
                    if (sel) Theme.Stroke(g, it.Rect, Theme.Accent, it.Rect.Height / 2f, Math.Max(1, s));
                    using (var tb = new SolidBrush(fg)) g.DrawString(it.Label, fBtn, tb, it.Rect, sf);
                }
            }
        }

        // Win32 UpdateLayeredWindow
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true)] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true)] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] static extern bool DeleteObject(IntPtr hObject);

        void ApplyLayeredBitmap(Bitmap bitmap)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero, oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var sz = new SIZE { cx = bitmap.Width, cy = bitmap.Height };
                var src = new POINT { x = 0, y = 0 };
                var topPos = new POINT { x = Left, y = Top };
                var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(Handle, screenDc, ref topPos, ref sz, memDc, ref src, 0, ref blend, 2);
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero) { SelectObject(memDc, oldBitmap); DeleteObject(hBitmap); }
                DeleteDC(memDc);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideOverlay(); }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
    }
}
