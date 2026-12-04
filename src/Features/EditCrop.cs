using System;
using System.Drawing;

namespace Blend
{
    enum CropHandle { None, Move, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

    // Pure coordinate mapping, aspect presets, even-dimension clamping, and handle drag math for the interactive video crop tool.
    static class EditCrop
    {
        public const int MinVideoPixels = 16;
        public const float MinDisplayPixels = 28f;

        public static readonly (string Key, string Label)[] Presets =
        {
            ("free", "Free"),
            ("16:9", "16:9"),
            ("9:16", "9:16"),
            ("4:3", "4:3"),
            ("1:1", "1:1"),
        };

        public static double? AspectRatio(string preset)
        {
            switch (preset)
            {
                case "16:9": return 16.0 / 9.0;
                case "9:16": return 9.0 / 16.0;
                case "4:3": return 4.0 / 3.0;
                case "1:1": return 1.0;
                default: return null;
            }
        }

        // Aspect-fit rectangle of a video inside host client size
        public static RectangleF FitRect(Size host, int vidW, int vidH)
        {
            if (host.Width <= 0 || host.Height <= 0) return RectangleF.Empty;
            if (vidW <= 0 || vidH <= 0) return new RectangleF(0, 0, host.Width, host.Height);
            double scale = Math.Min(host.Width / (double)vidW, host.Height / (double)vidH);
            float w = (float)(vidW * scale), h = (float)(vidH * scale);
            return new RectangleF((host.Width - w) / 2f, (host.Height - h) / 2f, w, h);
        }

        // Guarantee >= MinVideoPixels (when source permits), strictly even W/H, and fully within [0..srcW, 0..srcH]
        public static CropRect ClampEven(CropRect r, int srcW, int srcH)
        {
            if (srcW < 2 || srcH < 2) return new CropRect(Math.Max(2, r.W & ~1), Math.Max(2, r.H & ~1), Math.Max(0, r.X), Math.Max(0, r.Y));
            int maxW = srcW & ~1, maxH = srcH & ~1;
            int minW = Math.Min(maxW, MinVideoPixels), minH = Math.Min(maxH, MinVideoPixels);
            int w = Math.Max(minW, Math.Min(maxW, r.W & ~1));
            int h = Math.Max(minH, Math.Min(maxH, r.H & ~1));
            int x = Math.Max(0, Math.Min(srcW - w, r.X));
            int y = Math.Max(0, Math.Min(srcH - h, r.Y));
            return new CropRect(w, h, x, y);
        }

        public static bool IsFullFrame(CropRect r, int srcW, int srcH) =>
            srcW > 0 && srcH > 0 && r.X <= 2 && r.Y <= 2 && r.W >= (srcW & ~1) - 4 && r.H >= (srcH & ~1) - 4;

        public static CropRect DisplayToSource(RectangleF displayCrop, RectangleF videoBox, int srcW, int srcH)
        {
            if (videoBox.Width <= 1 || videoBox.Height <= 1 || srcW < 2 || srcH < 2)
                return ClampEven(new CropRect(srcW, srcH, 0, 0), srcW, srcH);

            double nx1 = Math.Max(0, Math.Min(1, (displayCrop.Left - videoBox.Left) / videoBox.Width));
            double ny1 = Math.Max(0, Math.Min(1, (displayCrop.Top - videoBox.Top) / videoBox.Height));
            double nx2 = Math.Max(0, Math.Min(1, (displayCrop.Right - videoBox.Left) / videoBox.Width));
            double ny2 = Math.Max(0, Math.Min(1, (displayCrop.Bottom - videoBox.Top) / videoBox.Height));

            int x = (int)Math.Round(nx1 * srcW);
            int y = (int)Math.Round(ny1 * srcH);
            int w = (int)Math.Round((nx2 - nx1) * srcW);
            int h = (int)Math.Round((ny2 - ny1) * srcH);
            // Snap to nearest even multiple
            w = (w + 1) & ~1;
            h = (h + 1) & ~1;
            return ClampEven(new CropRect(w, h, x, y), srcW, srcH);
        }

        public static RectangleF SourceToDisplay(CropRect crop, RectangleF videoBox, int srcW, int srcH)
        {
            if (videoBox.Width <= 0 || videoBox.Height <= 0 || srcW <= 0 || srcH <= 0) return videoBox;
            var c = ClampEven(crop, srcW, srcH);
            float sx = videoBox.Width / srcW, sy = videoBox.Height / srcH;
            return new RectangleF(videoBox.X + c.X * sx, videoBox.Y + c.Y * sy, c.W * sx, c.H * sy);
        }

        public static CropRect ApplyAspectPreset(CropRect current, string preset, int srcW, int srcH)
        {
            double? ratio = AspectRatio(preset);
            if (!ratio.HasValue || srcW < 2 || srcH < 2) return ClampEven(current, srcW, srcH);
            double r = ratio.Value;

            // Fit max rectangle of aspect ratio inside source dimensions centered around current crop center (clamped to bounds)
            var cur = ClampEven(current, srcW, srcH);
            double cx = cur.X + cur.W / 2.0, cy = cur.Y + cur.H / 2.0;

            int w, h;
            if (cur.W / (double)Math.Max(1, cur.H) > r)
            {
                h = cur.H;
                w = (int)Math.Round(h * r);
                if (w > srcW) { w = srcW; h = (int)Math.Round(w / r); }
            }
            else
            {
                w = cur.W;
                h = (int)Math.Round(w / r);
                if (h > srcH) { h = srcH; w = (int)Math.Round(h * r); }
            }
            w = Math.Max(MinVideoPixels, Math.Min(srcW & ~1, (w + 1) & ~1));
            h = Math.Max(MinVideoPixels, Math.Min(srcH & ~1, (h + 1) & ~1));
            int x = (int)Math.Round(cx - w / 2.0);
            int y = (int)Math.Round(cy - h / 2.0);
            return ClampEven(new CropRect(w, h, x, y), srcW, srcH);
        }

        public static RectangleF Drag(RectangleF startBox, CropHandle handle, PointF delta, RectangleF bounds, double? aspectRatio)
        {
            if (bounds.Width < MinDisplayPixels || bounds.Height < MinDisplayPixels) return startBox;
            float l = startBox.Left, t = startBox.Top, r = startBox.Right, b = startBox.Bottom;
            float min = Math.Min(MinDisplayPixels, Math.Min(bounds.Width, bounds.Height));

            if (handle == CropHandle.Move)
            {
                float dx = Math.Max(bounds.Left - l, Math.Min(bounds.Right - r, delta.X));
                float dy = Math.Max(bounds.Top - t, Math.Min(bounds.Bottom - b, delta.Y));
                return new RectangleF(l + dx, t + dy, startBox.Width, startBox.Height);
            }

            if (handle == CropHandle.TopLeft || handle == CropHandle.Left || handle == CropHandle.BottomLeft)
                l = Math.Max(bounds.Left, Math.Min(r - min, l + delta.X));
            if (handle == CropHandle.TopLeft || handle == CropHandle.Top || handle == CropHandle.TopRight)
                t = Math.Max(bounds.Top, Math.Min(b - min, t + delta.Y));
            if (handle == CropHandle.TopRight || handle == CropHandle.Right || handle == CropHandle.BottomRight)
                r = Math.Min(bounds.Right, Math.Max(l + min, r + delta.X));
            if (handle == CropHandle.BottomLeft || handle == CropHandle.Bottom || handle == CropHandle.BottomRight)
                b = Math.Min(bounds.Bottom, Math.Max(t + min, b + delta.Y));

            if (aspectRatio.HasValue)
            {
                float ar = (float)aspectRatio.Value;
                float w = r - l, h = b - t;
                bool horizAnchor = handle == CropHandle.Top || handle == CropHandle.Bottom;
                if (horizAnchor)
                {
                    w = h * ar;
                    float cx = (l + r) / 2f;
                    l = cx - w / 2f; r = cx + w / 2f;
                    if (l < bounds.Left) { l = bounds.Left; r = Math.Min(bounds.Right, l + w); }
                    if (r > bounds.Right) { r = bounds.Right; l = Math.Max(bounds.Left, r - w); }
                    h = (r - l) / ar;
                    if (handle == CropHandle.Top) t = b - h; else b = t + h;
                }
                else
                {
                    float wantH = w / ar;
                    if (handle == CropHandle.TopLeft || handle == CropHandle.TopRight)
                    {
                        float nt = b - wantH;
                        if (nt < bounds.Top) { nt = bounds.Top; wantH = b - nt; w = wantH * ar; }
                        t = nt;
                        if (handle == CropHandle.TopLeft) l = r - w; else r = l + w;
                    }
                    else
                    {
                        float nb = t + wantH;
                        if (nb > bounds.Bottom) { nb = bounds.Bottom; wantH = nb - t; w = wantH * ar; }
                        b = nb;
                        if (handle == CropHandle.BottomLeft) l = r - w; else r = l + w;
                    }
                }
            }
            return RectangleF.FromLTRB(l, t, r, b);
        }
    }
}
