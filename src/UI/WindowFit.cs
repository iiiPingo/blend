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
    }
}
