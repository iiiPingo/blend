using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // Copy frame: the picture as you see it (Anime4K-upscaled when it's on), never Blend's controls,
    // and without subtitles unless asked for.
    static class FrameCopy
    {
        // which screenshot-raw mode to use (pure, tested)
        //  upscaled: "window" = the rendered picture at its on-screen size, shaders applied; we hide subs first ourselves
        //  otherwise: the decoded frame at full size, with or without subs
        public static string Mode(bool withSubs, bool upscaled) => upscaled ? "window" : withSubs ? "subtitles" : "video";

        // the picture inside a window capture (the black margins around it cut off), scaled to the capture size
        public static Rectangle VideoRect(int frameW, int frameH, int osdW, int osdH, int ml, int mt, int mr, int mb)
        {
            var full = new Rectangle(0, 0, frameW, frameH);
            if (osdW <= 0 || osdH <= 0) return full;
            double sx = frameW / (double)osdW, sy = frameH / (double)osdH;
            var r = Rectangle.FromLTRB((int)Math.Round(ml * sx), (int)Math.Round(mt * sy), (int)Math.Round((osdW - mr) * sx), (int)Math.Round((osdH - mb) * sy));
            r.Intersect(full);
            return r.Width >= 16 && r.Height >= 16 ? r : full;
        }

        public static Bitmap Capture(IPlayer p, bool withSubs, bool upscaled)
        {
            string mode = Mode(withSubs, upscaled);
            bool hideSubs = upscaled && !withSubs;
            string subs = null, subs2 = null;
            if (hideSubs)
            {
                subs = p.Get("sub-visibility");
                subs2 = p.Get("secondary-sub-visibility");
                p.Set("sub-visibility", "no");
                p.Set("secondary-sub-visibility", "no");
            }
            RawFrame f;
            try { f = p.Screenshot(mode); }
            finally
            {
                if (hideSubs)
                {
                    p.Set("sub-visibility", string.IsNullOrEmpty(subs) ? "yes" : subs);
                    p.Set("secondary-sub-visibility", string.IsNullOrEmpty(subs2) ? "yes" : subs2);
                }
            }
            if (f == null) return null;
            var bmp = ToBitmap(f);
            if (mode != "window") return bmp;
            var r = VideoRect(f.Width, f.Height, Int(p, "osd-dimensions/w"), Int(p, "osd-dimensions/h"),
                Int(p, "osd-dimensions/ml"), Int(p, "osd-dimensions/mt"), Int(p, "osd-dimensions/mr"), Int(p, "osd-dimensions/mb"));
            if (r.Size == bmp.Size) return bmp;
            using (bmp) return bmp.Clone(r, PixelFormat.Format32bppRgb);
        }

        static int Int(IPlayer p, string prop) => int.TryParse(p.Get(prop), out int v) ? v : 0;

        // bgr0 rows -> 32bpp bitmap
        public static Bitmap ToBitmap(RawFrame f)
        {
            var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                int row = Math.Min(f.Width * 4, Math.Min(f.Stride, Math.Abs(bd.Stride)));
                for (int y = 0; y < f.Height; y++)
                    Marshal.Copy(f.Data, y * f.Stride, bd.Scan0 + y * bd.Stride, row);
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        // DIB for every app, plus PNG for the ones that prefer it (Discord, browsers, Office)
        public static bool ToClipboard(Bitmap bmp)
        {
            if (bmp == null) return false;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.Bitmap, true, bmp);
                var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                data.SetData("PNG", false, ms);
                Clipboard.SetDataObject(data, true, 5, 100);
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }
    }
}
