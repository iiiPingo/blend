using System;
using System.Windows.Forms;

namespace Blend
{
    // The black panel mpv draws into (wid). Clicks on the video arrive as WM_PARENTNOTIFY from mpv's child window.
    sealed class VideoHost : Control
    {
        public event Action<MouseButtons> VideoMouseDown;

        public VideoHost()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            BackColor = Theme.Video;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // mpv covers this once it runs; before that (or with no file) plain black
            using (var b = new System.Drawing.SolidBrush(BackColor)) e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_PARENTNOTIFY = 0x0210, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_XBUTTONDOWN = 0x020B;
            if (m.Msg == WM_PARENTNOTIFY)
            {
                int ev = (int)((long)m.WParam & 0xFFFF);
                if (ev == WM_LBUTTONDOWN) VideoMouseDown?.Invoke(MouseButtons.Left);
                else if (ev == WM_RBUTTONDOWN) VideoMouseDown?.Invoke(MouseButtons.Right);
                else if (ev == WM_MBUTTONDOWN) VideoMouseDown?.Invoke(MouseButtons.Middle);
                else if (ev == WM_XBUTTONDOWN) VideoMouseDown?.Invoke(MouseButtons.XButton1);
            }
            base.WndProc(ref m);
        }
    }
}
