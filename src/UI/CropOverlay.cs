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
    // Interactive per-pixel alpha layered overlay over the video host for visual crop adjustment in Edit Mode.
    // Drag corners/edges/interior to adjust crop; pick aspect presets or Match black bars in the floating top pill bar.
    sealed class CropOverlay : Form
    {
        readonly float s;
        readonly Font fPill, fSmall;
        readonly Dictionary<string, Rectangle> pillHits = new Dictionary<string, Rectangle>();

        CropHandle hoverHandle = CropHandle.None, dragHandle = CropHandle.None;
        string hoverPill, activePreset = "free";
        RectangleF dragStartBox, currentDisplayBox, videoBox;
        Point dragOrigin;
        int srcW = 1920, srcH = 1080;
        CropRect cropRect = new CropRect(1920, 1080, 0, 0);

        public event Action<CropRect> CropChanged;
        public event Action MatchBlackBars, ResetCrop, CloseCrop;

        public CropOverlay(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            fPill = Theme.UiSemi(9f);
            fSmall = Theme.Ui(8.5f);
        }

        int S(float v) => (int)Math.Round(v * s);
        public bool Dragging => dragHandle != CropHandle.None;
        public CropRect CurrentCrop => cropRect;
        public string ActivePreset => activePreset;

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

        public void Configure(Rectangle screenClientRect, RectangleF videoDisplayRect, int videoW, int videoH, CropRect? initial)
        {
            srcW = Math.Max(2, videoW);
            srcH = Math.Max(2, videoH);
            videoBox = videoDisplayRect.Width > 1 && videoDisplayRect.Height > 1 ? videoDisplayRect : new RectangleF(0, 0, screenClientRect.Width, screenClientRect.Height);
            cropRect = initial.HasValue ? EditCrop.ClampEven(initial.Value, srcW, srcH) : new CropRect(srcW & ~1, srcH & ~1, 0, 0);
            currentDisplayBox = EditCrop.SourceToDisplay(cropRect, videoBox, srcW, srcH);
            if (Bounds != screenClientRect) Bounds = screenClientRect;
            if (IsHandleCreated && Visible) RedrawLayered();
        }

        public void SetPreset(string preset)
        {
            activePreset = preset ?? "free";
            cropRect = EditCrop.ApplyAspectPreset(cropRect, activePreset, srcW, srcH);
            currentDisplayBox = EditCrop.SourceToDisplay(cropRect, videoBox, srcW, srcH);
            CropChanged?.Invoke(cropRect);
            RedrawLayered();
        }

        public void SetCrop(CropRect r)
        {
            cropRect = EditCrop.ClampEven(r, srcW, srcH);
            currentDisplayBox = EditCrop.SourceToDisplay(cropRect, videoBox, srcW, srcH);
            CropChanged?.Invoke(cropRect);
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
            dragHandle = CropHandle.None;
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
            var r = currentDisplayBox;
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

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragHandle != CropHandle.None)
            {
                var delta = new PointF(e.X - dragOrigin.X, e.Y - dragOrigin.Y);
                currentDisplayBox = EditCrop.Drag(dragStartBox, dragHandle, delta, videoBox, EditCrop.AspectRatio(activePreset));
                cropRect = EditCrop.DisplayToSource(currentDisplayBox, videoBox, srcW, srcH);
                CropChanged?.Invoke(cropRect);
                RedrawLayered();
                return;
            }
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
            if (e.Button != MouseButtons.Left) return;
            LayoutPills(Width);
            string hp = pillHits.FirstOrDefault(kv => kv.Value.Contains(e.Location)).Key;
            if (hp != null)
            {
                if (hp.StartsWith("aspect:")) SetPreset(hp.Substring(7));
                else if (hp == "bars") MatchBlackBars?.Invoke();
                else if (hp == "reset") ResetCrop?.Invoke();
                else if (hp == "done") CloseCrop?.Invoke();
                return;
            }
            var hh = HitHandleAt(e.Location);
            if (hh == CropHandle.None) return;
            dragHandle = hh;
            dragStartBox = currentDisplayBox;
            dragOrigin = e.Location;
            Capture = true;
            RedrawLayered();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragHandle == CropHandle.None) return;
            dragHandle = CropHandle.None;
            Capture = false;
            currentDisplayBox = EditCrop.SourceToDisplay(cropRect, videoBox, srcW, srcH);
            RedrawLayered();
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

        static List<(string Key, string Label, Rectangle Rect)> BuildPills(int width, float s, out RectangleF strip)
        {
            int S_(float v) => (int)Math.Round(v * s);
            var defs = new (string Key, string Label, int W)[]
            {
                ("aspect:free", "Free", S_(50)),
                ("aspect:16:9", "16:9", S_(48)),
                ("aspect:9:16", "9:16", S_(48)),
                ("aspect:4:3", "4:3", S_(44)),
                ("aspect:1:1", "1:1", S_(42)),
                ("bars", "Black bars", S_(84)),
                ("reset", "Reset", S_(56)),
                ("done", "Done", S_(54)),
            };
            int gap = S_(6), ph = S_(28);
            int total = defs.Sum(x => x.W) + gap * (defs.Length - 1) + S_(16);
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
                    PaintOverlay(g, Size, s, currentDisplayBox, cropRect, activePreset, hoverPill, dragHandle != CropHandle.None, true, pillHits);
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
            }

            // Floating preset pill bar near top (built first so size badge avoids covering it)
            var pills = BuildPills(area.Width, s, out var strip);

            // Live pixel-size badge
            string sizeText = pixelCrop.W + "x" + pixelCrop.H;
            using (var fSize = Theme.UiSemi(9f))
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

            using (var fBtn = Theme.UiSemi(8.75f))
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
            if (disposing) { fPill.Dispose(); fSmall.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
