using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// DeskRun.exe <exe> [args...]
// Runs a program on a fresh, hidden Win32 desktop (CreateDesktop + CreateProcess lpDesktop), so any window it
// makes can never show up on, or take focus from, the real desktop. Its output comes back through a temp file
// (BLEND_TEST_OUT), the exit code is passed on, and the desktop is closed afterwards.
static class DeskRun
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    static int Main(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine("usage: DeskRun <exe> [args]"); return 2; }
        string name = "BlendTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string outFile = Path.Combine(Path.GetTempPath(), name + ".txt");
        IntPtr desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000u /* GENERIC_ALL */, IntPtr.Zero);
        if (desk == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed: " + new Win32Exception().Message); return 2; }
        try
        {
            Environment.SetEnvironmentVariable("BLEND_TEST_OUT", outFile);
            var cmd = new StringBuilder();
            foreach (var a in args) cmd.Append(cmd.Length > 0 ? " " : "").Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
            var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = name, dwFlags = 1 /* STARTF_USESHOWWINDOW */, wShowWindow = 4 /* SW_SHOWNOACTIVATE */ };
            if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /* CREATE_NO_WINDOW */, IntPtr.Zero, null, ref si, out var pi))
            { Console.Error.WriteLine("CreateProcess failed: " + new Win32Exception().Message); return 2; }
            uint code;
            try
            {
                if (WaitForSingleObject(pi.hProcess, 10 * 60 * 1000) != 0) { TerminateProcess(pi.hProcess, 3); Console.Error.WriteLine("timed out"); }
                GetExitCodeProcess(pi.hProcess, out code);
            }
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
            if (File.Exists(outFile)) Console.Write(File.ReadAllText(outFile));
            return (int)code;
        }
        finally
        {
            CloseDesktop(desk);
            try { File.Delete(outFile); } catch { }
        }
    }
}
