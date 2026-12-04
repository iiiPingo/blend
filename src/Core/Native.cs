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
