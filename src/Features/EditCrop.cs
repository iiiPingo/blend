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

        public static readonly RectangleF Full = new RectangleF(0, 0, 1, 1);

        // ---------------------------------------------------------------- normalized crops (0..1 of the picture)
        // The editor keeps its crop as a fraction of the picture, in the frame as ffmpeg decodes it (container
        // rotation applied, Blend's own Rotate not). That one value maps to the window (letterboxed, rotated as
        // shown), to mpv's live video-crop (stored pixels) and to the export (ffmpeg crop=w:h:x:y).

        public static RectangleF Clamp01(RectangleF n)
        {
            float l = Math.Max(0, Math.Min(1, n.Left)), t = Math.Max(0, Math.Min(1, n.Top));
            float r = Math.Max(l, Math.Min(1, n.Right)), b = Math.Max(t, Math.Min(1, n.Bottom));
            return RectangleF.FromLTRB(l, t, r, b);
        }

        public static bool IsFull(RectangleF n, float slack = 0.004f) =>
            n.Left <= slack && n.Top <= slack && n.Right >= 1 - slack && n.Bottom >= 1 - slack;

        // a rectangle on screen to a fraction of the picture shown in videoBox (the letterboxed video area)
        public static RectangleF Normalize(RectangleF display, RectangleF videoBox)
        {
            if (videoBox.Width <= 0 || videoBox.Height <= 0) return Full;
            return Clamp01(new RectangleF((display.X - videoBox.X) / videoBox.Width, (display.Y - videoBox.Y) / videoBox.Height,
                display.Width / videoBox.Width, display.Height / videoBox.Height));
        }

        public static RectangleF Denormalize(RectangleF n, RectangleF videoBox) =>
            new RectangleF(videoBox.X + n.X * videoBox.Width, videoBox.Y + n.Y * videoBox.Height, n.Width * videoBox.Width, n.Height * videoBox.Height);

        // the same region after the picture turns clockwise by degrees (0, 90, 180, 270)
        public static RectangleF Rotate(RectangleF n, int degrees)
        {
            switch (MediaProbe.NormalizeRotation(degrees))
            {
                case 90: return new RectangleF(1 - n.Bottom, n.X, n.Height, n.Width);
                case 180: return new RectangleF(1 - n.Right, 1 - n.Bottom, n.Width, n.Height);
                case 270: return new RectangleF(n.Y, 1 - n.Right, n.Height, n.Width);
                default: return n;
            }
        }

        // a fraction of the picture to whole pixels: even width and height, inside the frame
        public static CropRect ToPixels(RectangleF n, int w, int h)
        {
            n = Clamp01(n);
            int x = (int)Math.Round(n.X * w), y = (int)Math.Round(n.Y * h);
            int cw = (int)Math.Round(n.Width * w), ch = (int)Math.Round(n.Height * h);
            return ClampEven(new CropRect((cw + 1) & ~1, (ch + 1) & ~1, x, y), w, h);
        }

        public static RectangleF FromPixels(CropRect c, int w, int h) =>
            w <= 0 || h <= 0 ? Full : Clamp01(new RectangleF(c.X / (float)w, c.Y / (float)h, c.W / (float)w, c.H / (float)h));

        // the frame ffmpeg filters see: stored size, turned by the container's rotation (it auto-rotates)
        public static Size FrameSize(int storedW, int storedH, int containerRotation)
        {
            int r = MediaProbe.NormalizeRotation(containerRotation);
            return r == 90 || r == 270 ? new Size(storedH, storedW) : new Size(storedW, storedH);
        }

        // the editor crop for the export: pixels in the decoded frame
        public static CropRect? ForExport(RectangleF? n, int storedW, int storedH, int containerRotation)
        {
            if (!n.HasValue || IsFull(n.Value) || storedW < 2 || storedH < 2) return null;
            var f = FrameSize(storedW, storedH, containerRotation);
            return ToPixels(n.Value, f.Width, f.Height);
        }

        // mpv's video-crop works on the stored (unrotated) pixels
        public static CropRect ForMpv(RectangleF n, int storedW, int storedH, int containerRotation) =>
            ToPixels(Rotate(n, 360 - MediaProbe.NormalizeRotation(containerRotation)), storedW, storedH);

        // an aspect preset on a fraction of the picture, worked out in real pixels (pixW x pixH is the picture as shown)
        public static RectangleF ApplyAspect(RectangleF n, string preset, int pixW, int pixH)
        {
            if (!AspectRatio(preset).HasValue || pixW < 2 || pixH < 2) return Clamp01(n);
            return FromPixels(ApplyAspectPreset(ToPixels(n, pixW, pixH), preset, pixW, pixH), pixW, pixH);
        }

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
