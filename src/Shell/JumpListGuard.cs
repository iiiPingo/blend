using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Blend
{
    // Keeps Blend's taskbar right-click menu (the Jump List) free of a "Recent" list.
    // Windows adds a file there whenever one is opened through Explorer or an open dialog; this empties Blend's own
    // list again and commits an empty custom list, so Windows has nothing to show for Blend. It only ever touches
    // Blend's own AppUserModelID (Blend sets none, so the process's own implicit one), never other apps' lists and
    // never the global privacy settings. Blend's in-app "Recently played" strip is a separate store and stays.
    // Every call is wrapped: a Windows without the shell objects, or a failing COM call, is a quiet no-op.
    static class JumpListGuard
    {
        // tests swap this out to stand in for the shell (return true when it ran, throw to simulate a COM failure)
        static readonly Func<bool> Shell = ClearNative;
        internal static Func<bool> Backend = Shell;

        static int running;
        public static int Runs { get; private set; }
        public static int Failures { get; private set; }

        public static bool Supported =>
            Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version >= new Version(6, 1);

        // the real shell is only used on Windows and never in a sandboxed run (tests, trials), so those never touch
        // the real taskbar; a stand-in backend always runs
        static bool CannotRun => ReferenceEquals(Backend, Shell) && (Paths.Sandbox != null || !Supported);

        // now, on the calling thread (exit). True when the shell did the clearing.
        public static bool Clear()
        {
            try
            {
                if (CannotRun) return false;
                bool ok = Backend();
                Runs++;
                return ok;
            }
            catch
            {
                Failures++;       // nothing about the file or the machine goes anywhere, not even the crash log
                return false;
            }
        }

        // on a short-lived STA thread, optionally after a pause (startup and after a file opens: Explorer may add
        // its entry a moment after the process starts), so the window never waits on the shell
        public static void ClearSoon(int delayMs = 0)
        {
            try
            {
                if (CannotRun) return;
                if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return;
                var t = new Thread(() =>
                {
                    try
                    {
                        if (delayMs > 0) Thread.Sleep(delayMs);
                        Clear();
                    }
                    finally { Interlocked.Exchange(ref running, 0); }
                }) { IsBackground = true, Name = "Blend jump list" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            catch { Failures++; Interlocked.Exchange(ref running, 0); }
        }

        static readonly Guid ClsidApplicationDestinations = new Guid("86c14003-4d6b-4ef3-a7b4-0506663b2e68");
        static readonly Guid ClsidDestinationList = new Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6");
        static readonly Guid IidObjectArray = new Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9");

        static bool ClearNative()
        {
            bool did = false;
            // 1. every destination Windows collected for Blend
            var t1 = Type.GetTypeFromCLSID(ClsidApplicationDestinations, false);
            if (t1 != null)
            {
                object o = null;
                try
                {
                    o = Activator.CreateInstance(t1);
                    ((IApplicationDestinations)o).RemoveAllDestinations();
                    did = true;
                }
                finally { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            }
            // 2. an empty custom list: with one committed, Windows shows only what the app lists, which is nothing
            var t2 = Type.GetTypeFromCLSID(ClsidDestinationList, false);
            if (t2 != null)
            {
                object o = null, removed = null;
                try
                {
                    o = Activator.CreateInstance(t2);
                    var list = (ICustomDestinationList)o;
                    var iid = IidObjectArray;
                    list.BeginList(out uint _, ref iid, out removed);
                    list.CommitList();
                    did = true;
                }
                finally
                {
                    if (removed != null && Marshal.IsComObject(removed)) Marshal.ReleaseComObject(removed);
                    if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
                }
            }
            return did;
        }

        [ComImport, Guid("12337d35-94c6-48a0-bce7-6a9c69d4d600"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IApplicationDestinations
        {
            void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
            void RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object destination);
            void RemoveAllDestinations();
        }

        [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICustomDestinationList
        {
            void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
            void BeginList(out uint minSlots, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object removed);
            void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, [MarshalAs(UnmanagedType.IUnknown)] object items);
            void AppendKnownCategory(int category);
            void AddUserTasks([MarshalAs(UnmanagedType.IUnknown)] object tasks);
            void CommitList();
            void GetRemovedDestinations([In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object removed);
            void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string appId);
            void AbortList();
        }
    }
}
