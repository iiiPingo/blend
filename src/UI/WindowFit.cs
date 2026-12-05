using System;
using System.Drawing;

namespace Blend
{
    // Pin's sizes (pure, tested): going to and from the mini-player keeps the shape the window has right now,
    // scaled to about the size it is going to, never a remembered shape from before.
    static class WindowFit
    {
        public const double SameShape = 0.01;      // within 1%: the remembered size already has this shape, use it as it is

        public static double Aspect(Size s) => s.Height > 0 ? s.Width / (double)s.Height : 16.0 / 9.0;

        public static bool SameAspect(Size a, Size b) => a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0 &&
            Math.Abs(Aspect(a) / Aspect(b) - 1) <= SameShape;

        // a size with shape's aspect and about want's area, kept between min and max (as far as the shape allows)
        public static Size Scale(Size shape, Size want, Size min, Size max)
        {
            double a = Aspect(shape);
            double area = Math.Max(1, (double)want.Width * Math.Max(1, want.Height));
            double w = Math.Sqrt(area * a), h = w / a;
            // too big for the screen: shrink, same shape
            if (max.Width > 0 && w > max.Width) { w = max.Width; h = w / a; }
            if (max.Height > 0 && h > max.Height) { h = max.Height; w = h * a; }
            // too small: grow, same shape, unless that would not fit
            if (w < min.Width) { w = min.Width; h = w / a; }
            if (h < min.Height) { h = min.Height; w = h * a; }
            // fitting the screen wins over the minimum: shrink, same shape
            if (max.Width > 0 && w > max.Width) { w = max.Width; h = w / a; }
            if (max.Height > 0 && h > max.Height) { h = max.Height; w = h * a; }
            return new Size((int)Math.Round(w), (int)Math.Round(h));
        }

        // put a rect of this size where the old one sat: at the corner of 'from' closest to the screen's edge
        // (a mini-player tucked in a corner stays there), inside the work area
        public static Rectangle Anchor(Rectangle from, Size size, Rectangle work, bool corner)
        {
            int x, y;
            if (corner)
            {
                bool right = from.Left + from.Width / 2 > work.Left + work.Width / 2;
                bool bottom = from.Top + from.Height / 2 > work.Top + work.Height / 2;
                x = right ? from.Right - size.Width : from.Left;
                y = bottom ? from.Bottom - size.Height : from.Top;
            }
            else
            {
                x = from.Left + (from.Width - size.Width) / 2;
                y = from.Top + (from.Height - size.Height) / 2;
            }
            x = Math.Max(work.Left, Math.Min(work.Right - size.Width, x));
            y = Math.Max(work.Top, Math.Min(work.Bottom - size.Height, y));
            return new Rectangle(x, y, size.Width, size.Height);
        }

        // Keep the window at its current top-left position when resizing (e.g. toggling Pin),
        // clamped safely inside the monitor's working area so it never jumps to an old spot.
        public static Rectangle StayInPlace(Rectangle current, Size size, Rectangle work)
        {
            int w = Math.Min(size.Width, Math.Max(1, work.Width));
            int h = Math.Min(size.Height, Math.Max(1, work.Height));
            int x = Math.Max(work.Left, Math.Min(work.Right - w, current.Left));
            int y = Math.Max(work.Top, Math.Min(work.Bottom - h, current.Top));
            return new Rectangle(x, y, w, h);
        }

        // Rescale a saved window rectangle proportionally when moving to a monitor with different DPI / work area.
        public static Rectangle RescaleRect(Rectangle rect, Rectangle fromWork, Rectangle toWork, float fromScale, float toScale, Size minSize)
        {
            if (rect.Width <= 0 || rect.Height <= 0 || toWork.Width <= 0 || toWork.Height <= 0) return rect;
            float ratio = fromScale > 0.1f && toScale > 0.1f ? toScale / fromScale : 1f;
            int w = (int)Math.Round(rect.Width * ratio);
            int h = (int)Math.Round(rect.Height * ratio);
            w = Math.Max(minSize.Width, Math.Min(toWork.Width, w));
            h = Math.Max(minSize.Height, Math.Min(toWork.Height, h));

            double rx = fromWork.Width > rect.Width ? (rect.Left - fromWork.Left) / (double)(fromWork.Width - rect.Width) : 0.5;
            double ry = fromWork.Height > rect.Height ? (rect.Top - fromWork.Top) / (double)(fromWork.Height - rect.Height) : 0.5;
            rx = Math.Max(0, Math.Min(1, rx));
            ry = Math.Max(0, Math.Min(1, ry));

            int x = toWork.Left + (int)Math.Round(rx * Math.Max(0, toWork.Width - w));
            int y = toWork.Top + (int)Math.Round(ry * Math.Max(0, toWork.Height - h));
            return new Rectangle(x, y, w, h);
        }

        // Displayed video shape after optional "Remove black bars" crop and user rotation (0/90/180/270).
        public static Size DisplayedShape(int frameW, int frameH, CropRect? crop, int rotateDeg)
        {
            int w = crop.HasValue && crop.Value.W > 1 && crop.Value.H > 1 ? crop.Value.W : frameW;
            int h = crop.HasValue && crop.Value.W > 1 && crop.Value.H > 1 ? crop.Value.H : frameH;
            if (w <= 1 || h <= 1) return Size.Empty;
            int rot = MediaProbe.NormalizeRotation(rotateDeg);
            return rot == 90 || rot == 270 ? new Size(h, w) : new Size(w, h);
        }

        // True when a normal window is snapped with Win+Arrow or Windows 11 Snap Layouts against the monitor's work area.
        public static bool IsSnapped(Rectangle bounds, Rectangle workArea, int fx, int fy)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return false;
            int visLeft = bounds.Left + fx;
            int visRight = bounds.Right - fx;
            int visTop = bounds.Top;
            int visBottom = bounds.Bottom - fy;
            int visW = visRight - visLeft;
            int visH = visBottom - visTop;
            if (visW <= 0 || visH <= 0) return false;

            const int tol = 4;
            bool atLeft = Math.Abs(visLeft - workArea.Left) <= tol;
            bool atRight = Math.Abs(visRight - workArea.Right) <= tol;
            bool atTop = Math.Abs(visTop - workArea.Top) <= tol;
            bool atBottom = Math.Abs(visBottom - workArea.Bottom) <= tol;

            // Full-height snap (Win+Left, Win+Right, 3-column Snap Layout, Shift+Win+Up)
            if (atTop && atBottom) return true;
            // Full-width top/bottom half snap
            if (atLeft && atRight && (atTop || atBottom)) return true;
            // Quarter / grid Snap Layout: flush with a corner and both sides match standard snap fractions
            if ((atLeft || atRight) && (atTop || atBottom) &&
                MatchesSnapFraction(visW, workArea.Width) && MatchesSnapFraction(visH, workArea.Height))
                return true;
            return false;
        }

        static bool MatchesSnapFraction(int size, int total)
        {
            if (total <= 0) return false;
            const int tol = 12;
            return Math.Abs(size * 2 - total) <= tol * 2 ||
                   Math.Abs(size * 3 - total) <= tol * 3 ||
                   Math.Abs(size * 3 - total * 2) <= tol * 3 ||
                   Math.Abs(size * 4 - total) <= tol * 4 ||
                   Math.Abs(size * 4 - total * 3) <= tol * 4;
        }

        // Pure WM_SIZING math: keeps the client (video) area locked to videoShape's aspect ratio while dragging any
        // edge or corner (WMSZ_LEFT..WMSZ_BOTTOMRIGHT). Keeps the opposite edge/corner anchored, respects minimum
        // window size and monitor working area, and stops cleanly at limits without jumping.
        public static Rectangle ConstrainResize(
            Rectangle proposed,
            Rectangle current,
            int edge,
            Size videoShape,
            Size frameSize,
            Size minWindow,
            Rectangle workArea)
        {
            if (videoShape.Width <= 0 || videoShape.Height <= 0) return proposed;
            double aspect = videoShape.Width / (double)videoShape.Height;
            int fw = Math.Max(0, frameSize.Width);
            int fh = Math.Max(0, frameSize.Height);

            bool anchorRight = edge == Native.WMSZ_LEFT || edge == Native.WMSZ_TOPLEFT || edge == Native.WMSZ_BOTTOMLEFT;
            bool anchorBottom = edge == Native.WMSZ_TOP || edge == Native.WMSZ_TOPLEFT || edge == Native.WMSZ_TOPRIGHT;

            bool driveWidth;
            switch (edge)
            {
                case Native.WMSZ_LEFT:
                case Native.WMSZ_RIGHT:
                    driveWidth = true;
                    break;
                case Native.WMSZ_TOP:
                case Native.WMSZ_BOTTOM:
                    driveWidth = false;
                    break;
                default:
                    // Corners follow whichever side moved more from the current bounds
                    int dw = Math.Abs(proposed.Width - current.Width);
                    int dh = Math.Abs(proposed.Height - current.Height);
                    driveWidth = dw >= dh;
                    break;
            }

            int anchorX = anchorRight ? proposed.Right : proposed.Left;
            int anchorY = anchorBottom ? proposed.Bottom : proposed.Top;

            double minCW = Math.Max(1, minWindow.Width - fw);
            double minCH = Math.Max(1, minWindow.Height - fh);

            // Compute available client room from the anchored edge to the monitor's working area edge
            double maxCW = double.PositiveInfinity;
            double maxCH = double.PositiveInfinity;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                int availWinW = anchorRight ? anchorX - workArea.Left : workArea.Right - anchorX;
                int availWinH = anchorBottom ? anchorY - workArea.Top : workArea.Bottom - anchorY;
                availWinW = Math.Min(workArea.Width, Math.Max(minWindow.Width, availWinW));
                availWinH = Math.Min(workArea.Height, Math.Max(minWindow.Height, availWinH));
                maxCW = Math.Max(1, availWinW - fw);
                maxCH = Math.Max(1, availWinH - fh);
            }

            double cw = Math.Max(1, proposed.Width - fw);
            double ch = Math.Max(1, proposed.Height - fh);
            if (driveWidth) ch = cw / aspect;
            else cw = ch * aspect;

            // Clamp to minimum while keeping exact aspect
            if (cw < minCW) { cw = minCW; ch = cw / aspect; }
            if (ch < minCH) { ch = minCH; cw = ch * aspect; }

            // Clamp to monitor working area while keeping exact aspect (stops cleanly at limit without jumping)
            if (cw > maxCW) { cw = maxCW; ch = cw / aspect; }
            if (ch > maxCH) { ch = maxCH; cw = ch * aspect; }

            int winW = Math.Max(1, (int)Math.Round(cw) + fw);
            int winH = Math.Max(1, (int)Math.Round(ch) + fh);

            int left = anchorRight ? anchorX - winW : anchorX;
            int top = anchorBottom ? anchorY - winH : anchorY;
            return new Rectangle(left, top, winW, winH);
        }

        // Ease-out cubic interpolation between two window rectangles (for smooth next-video shape transitions).
        public static Rectangle LerpRect(Rectangle from, Rectangle to, double progress)
        {
            double t = Math.Max(0, Math.Min(1, progress));
            double ease = 1 - Math.Pow(1 - t, 3);
            int Lerp(int a, int b) => (int)Math.Round(a + (b - a) * ease);
            return new Rectangle(
                Lerp(from.X, to.X),
                Lerp(from.Y, to.Y),
                Math.Max(1, Lerp(from.Width, to.Width)),
                Math.Max(1, Lerp(from.Height, to.Height)));
        }
    }
}
