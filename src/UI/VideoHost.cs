using System;
using System.Drawing;
using System.Windows.Forms;

namespace Blend
{
    // The black panel mpv draws into (wid). mpv's own child window is switched off for input, so every mouse
    // message (move, click, double click, release, side buttons) lands here and Blend decides what it means.
    sealed class VideoHost : Control
    {
        // true for a client point on the window's top resize grip (the window then handles it)
        public Func<Point, bool> TopGrip = null;

        public VideoHost()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            BackColor = Theme.Video;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // mpv covers this once it runs; before that (or with no file) plain black
            using (var b = new SolidBrush(BackColor)) e.Graphics.FillRectangle(b, ClientRectangle);
        }

        // switch off input on any child window (mpv's), so the mouse reaches this panel
        public int PassThrough()
        {
            if (!IsHandleCreated) return 0;
            int changed = 0;
            for (IntPtr c = Native.GetWindow(Handle, Native.GW_CHILD); c != IntPtr.Zero; c = Native.GetWindow(c, Native.GW_HWNDNEXT))
                if (Native.IsWindowEnabled(c)) { Native.EnableWindow(c, false); changed++; }
            return changed;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_PARENTNOTIFY && ((long)m.WParam & 0xFFFF) == 1 /* WM_CREATE */ && IsHandleCreated)
                BeginInvoke((Action)(() => PassThrough()));
            if (m.Msg == Native.WM_NCHITTEST && TopGrip != null && TopGrip(PointToClient(Native.LParamPoint(m.LParam))))
            {
                m.Result = (IntPtr)Native.HTTRANSPARENT;
                return;
            }
            base.WndProc(ref m);
        }
    }
}
