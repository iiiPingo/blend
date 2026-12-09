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
        public const int WM_NCCALCSIZE = 0x0083, WM_WINDOWPOSCHANGED = 0x0047, WM_NCHITTEST = 0x0084, WM_NCLBUTTONDOWN = 0x00A1, WM_MOUSEACTIVATE = 0x0021, WM_PARENTNOTIFY = 0x0210, WM_SYSCOMMAND = 0x0112;
        public const int WM_SIZING = 0x0214, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;
        public const int WMSZ_LEFT = 1, WMSZ_RIGHT = 2, WMSZ_TOP = 3, WMSZ_TOPLEFT = 4, WMSZ_TOPRIGHT = 5, WMSZ_BOTTOM = 6, WMSZ_BOTTOMLEFT = 7, WMSZ_BOTTOMRIGHT = 8;
        public const int VK_SHIFT = 0x10;
        public const int HTTRANSPARENT = -1, HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, MA_NOACTIVATE = 3;
        public const uint GW_HWNDNEXT = 2, GW_CHILD = 5;
        public const uint SC_SIZE = 0xF000, SC_MOVE = 0xF010, SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120;
        public const uint MF_BYCOMMAND = 0x0000, MF_ENABLED = 0x0000, MF_GRAYED = 0x0001;
        public const uint TPM_RIGHTBUTTON = 0x0002, TPM_RETURNCMD = 0x0100;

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
        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);
        [DllImport("user32.dll")] public static extern bool EnableMenuItem(IntPtr hMenu, uint uIDEnableItem, uint uEnable);
        [DllImport("user32.dll")] public static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr BeginDeferWindowPos(int count);
        [DllImport("user32.dll")] public static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool EndDeferWindowPos(IntPtr batch);
        public const uint SWP_MOVE_ONLY = 0x001D;      // NOSIZE | NOZORDER | NOREDRAW | NOACTIVATE
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(System.Drawing.Point p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern short GetKeyState(int nVirtKey);
        public static bool IsShiftDown() => (GetKeyState(VK_SHIFT) & 0x8000) != 0;

        public static System.Drawing.Point LParamPoint(IntPtr l) { long v = (long)l; return new System.Drawing.Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)); }
        public static IntPtr MakeLParam(System.Drawing.Point p) => (IntPtr)unchecked(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF));

        static int MetricForDpi(int index, uint dpi)
        {
            try { return GetSystemMetricsForDpi(index, dpi); }
            catch { return GetSystemMetrics(index); }
        }

        // thickness of the (invisible) resize frame: SM_CXSIZEFRAME / SM_CYSIZEFRAME plus SM_CXPADDEDBORDER
        public static int FrameX => GetSystemMetrics(32) + GetSystemMetrics(92);
        public static int FrameY => GetSystemMetrics(33) + GetSystemMetrics(92);
        public static int FrameXForDpi(uint dpi) => MetricForDpi(32, dpi) + MetricForDpi(92, dpi);
        public static int FrameYForDpi(uint dpi) => MetricForDpi(33, dpi) + MetricForDpi(92, dpi);
        public static int FrameXForDpi(IntPtr hwnd) => hwnd == IntPtr.Zero ? FrameX : FrameXForDpi(Dpi.DpiForWindow(hwnd));
        public static int FrameYForDpi(IntPtr hwnd) => hwnd == IntPtr.Zero ? FrameY : FrameYForDpi(Dpi.DpiForWindow(hwnd));

        // recompute the frame after switching fullscreen (SWP_NOMOVE | NOSIZE | NOZORDER | NOACTIVATE | FRAMECHANGED)
        public static void FrameChanged(IntPtr h) => SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0037);

        // lift a hover window above the other on-top windows without giving it focus (HWND_TOPMOST; NOSIZE | NOMOVE | NOACTIVATE)
        public static void RaiseTopMost(IntPtr h) => SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0013);

        // start moving (HTCAPTION) or resizing the window the way its own title bar would
        public static void StartSizeMove(IntPtr window, int hit)
        {
            ReleaseCapture();
            if (GetForegroundWindow() != window) SetForegroundWindow(window);
            var p = System.Windows.Forms.Cursor.Position;
            SendMessage(window, WM_NCLBUTTONDOWN, (IntPtr)hit, MakeLParam(p));
        }

        // show the normal Windows window menu (Restore, Move, Size, Minimize, Maximize, Close)
        public static void ShowSystemMenu(IntPtr hwnd, System.Drawing.Point screenPt, bool maximized, bool fullscreen, bool mini)
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr menu = GetSystemMenu(hwnd, false);
            if (menu == IntPtr.Zero) return;
            bool fixedState = maximized || fullscreen;
            EnableMenuItem(menu, SC_RESTORE, MF_BYCOMMAND | (maximized && !fullscreen ? MF_ENABLED : MF_GRAYED));
            EnableMenuItem(menu, SC_MOVE, MF_BYCOMMAND | (fixedState ? MF_GRAYED : MF_ENABLED));
            EnableMenuItem(menu, SC_SIZE, MF_BYCOMMAND | (fixedState ? MF_GRAYED : MF_ENABLED));
            EnableMenuItem(menu, SC_MINIMIZE, MF_BYCOMMAND | MF_ENABLED);
            EnableMenuItem(menu, SC_MAXIMIZE, MF_BYCOMMAND | (!fixedState && !mini ? MF_ENABLED : MF_GRAYED));
            EnableMenuItem(menu, SC_CLOSE, MF_BYCOMMAND | MF_ENABLED);
            if (GetForegroundWindow() != hwnd) SetForegroundWindow(hwnd);
            uint cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, screenPt.X, screenPt.Y, hwnd, IntPtr.Zero);
            if (cmd != 0) PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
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

        // ---------------------------------------------------------------- Recycle Bin (no NuGet)
        const uint FO_DELETE = 0x0003;
        const ushort FOF_SILENT = 0x0004;
        const ushort FOF_NOCONFIRMATION = 0x0010;
        const ushort FOF_ALLOWUNDO = 0x0040;
        const ushort FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct SHFILEOPSTRUCT32
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT64
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 op);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 op);

        public static bool SendToRecycleBin(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return false;
                string full = System.IO.Path.GetFullPath(path);
                ushort flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT);
                if (IntPtr.Size == 8)
                {
                    var op = new SHFILEOPSTRUCT64 { wFunc = FO_DELETE, pFrom = full + "\0\0", fFlags = flags };
                    return SHFileOperation64(ref op) == 0 && !op.fAnyOperationsAborted && !System.IO.File.Exists(full);
                }
                else
                {
                    var op = new SHFILEOPSTRUCT32 { wFunc = FO_DELETE, pFrom = full + "\0\0", fFlags = flags };
                    return SHFileOperation32(ref op) == 0 && !op.fAnyOperationsAborted && !System.IO.File.Exists(full);
                }
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }
    }
}
