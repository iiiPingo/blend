using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Soft feathered shadow under a floating popup: one click-through layered window kept right behind it.
    // Rendered once per size, then only moved and faded (no repainting while the popup glides).
    sealed class PopupChrome : IDisposable
    {
        readonly Surface.LayeredPopupWindow win = new Surface.LayeredPopupWindow(clickThrough: true);
        Size lastSize;
        float lastScale;

        public void Sync(Form f, float scale, float radius)
        {
            if (f == null || f.IsDisposed || !f.IsHandleCreated || !f.Visible) return;
            int pad = (int)Math.Round(18 * scale);
            byte alpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(f.Opacity * 255.0)));
            var rect = new Rectangle(f.Left - pad, f.Top - pad, f.Width + pad * 2, f.Height + pad * 2);
            if (!win.Visible || lastSize != f.Size || Math.Abs(lastScale - scale) > 0.001f)
            {
                lastSize = f.Size;
                lastScale = scale;
                IntPtr owner = f.Owner != null && f.Owner.IsHandleCreated ? f.Owner.Handle : IntPtr.Zero;
                int w = f.Width, h = f.Height;
                win.RenderAndShow(owner, rect, alpha, (g, sz) =>
                    Surface.DrawFeatheredShadow(g, new RectangleF(pad, pad, w, h), radius, 15f * scale, 5f * scale, 0.95f), f.Handle);
            }
            else win.MoveAndAlpha(rect.Location, alpha);
        }

        public void Hide() => win.Hide();
        public void Dispose() => win.Dispose();
    }
}
