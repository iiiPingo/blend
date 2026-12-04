using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Blend
{
    static class Native
    {
        public const int WM_COPYDATA = 0x004A;
        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xffff;
        public static readonly int WM_EXIT = RegisterWindowMessage("Blend.Exit.v1");
        public const string MainProp = "Blend.Main.v1";
        public const int CopyDataOpen = 0x42460001;   // dwData for "open this file"

        [StructLayout(LayoutKind.Sequential)]
        public struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref COPYDATASTRUCT l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr h, string name, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr h, string name);
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

        // ---------------------------------------------------------------- window chrome and input
        public const int WM_NCCALCSIZE = 0x0083, WM_WINDOWPOSCHANGED = 0x0047, WM_NCHITTEST = 0x0084, WM_NCLBUTTONDOWN = 0x00A1, WM_MOUSEACTIVATE = 0x0021, WM_PARENTNOTIFY = 0x0210;
        public const int HTTRANSPARENT = -1, HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, MA_NOACTIVATE = 3;
        public const uint GW_HWNDNEXT = 2, GW_CHILD = 5;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);

        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] public static extern bool EnableWindow(IntPtr h, bool enable);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(System.Drawing.Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);

        public static System.Drawing.Point LParamPoint(IntPtr l) { long v = (long)l; return new System.Drawing.Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)); }

        // thickness of the (invisible) resize frame: SM_CXSIZEFRAME / SM_CYSIZEFRAME plus SM_CXPADDEDBORDER
        public static int FrameX => GetSystemMetrics(32) + GetSystemMetrics(92);
        public static int FrameY => GetSystemMetrics(33) + GetSystemMetrics(92);

        // recompute the frame after switching fullscreen (SWP_NOMOVE | NOSIZE | NOZORDER | NOACTIVATE | FRAMECHANGED)
        public static void FrameChanged(IntPtr h) => SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0037);

        // start moving (HTCAPTION) or resizing the window the way its own title bar would
        public static void StartSizeMove(IntPtr window, int hit)
        {
            ReleaseCapture();
            var p = System.Windows.Forms.Cursor.Position;
            SendMessage(window, WM_NCLBUTTONDOWN, (IntPtr)hit, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
        }

        // the running Blend's main window (marked with a window property), or Zero
        public static IntPtr FindMain()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (GetProp(h, MainProp) != IntPtr.Zero) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // every running Blend main window (for --exit when multiple windows are open)
        public static System.Collections.Generic.List<IntPtr> FindAllMain()
        {
            var list = new System.Collections.Generic.List<IntPtr>();
            EnumWindows((h, l) =>
            {
                if (GetProp(h, MainProp) != IntPtr.Zero) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // hand a file to the running window; true when it took it
        public static bool SendOpen(IntPtr hwnd, string path)
        {
            byte[] b = Encoding.Unicode.GetBytes((path ?? "") + "\0");
            IntPtr mem = Marshal.AllocHGlobal(b.Length);
            try
            {
                Marshal.Copy(b, 0, mem, b.Length);
                var cds = new COPYDATASTRUCT { dwData = (IntPtr)CopyDataOpen, cbData = b.Length, lpData = mem };
                GetWindowThreadProcessId(hwnd, out int pid);
                AllowSetForegroundWindow(pid);
                return SendMessage(hwnd, WM_COPYDATA, IntPtr.Zero, ref cds) != IntPtr.Zero;
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        public static string ReadOpen(IntPtr lParam)
        {
            var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
            if (cds.dwData != (IntPtr)CopyDataOpen || cds.cbData <= 0 || cds.lpData == IntPtr.Zero) return null;
            return Marshal.PtrToStringUni(cds.lpData, cds.cbData / 2).TrimEnd('\0');
        }
    }
}
