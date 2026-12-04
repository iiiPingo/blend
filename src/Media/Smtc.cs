using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Blend
{
    enum SmtcButton { Play = 0, Pause = 1, Stop = 2, Next = 6, Previous = 7 }

    // Windows media controls (SMTC) for Blend's own window, with no packages: raw WinRT vtable calls.
    // Blend then shows up in the volume flyout, Echoa's Now Playing, and gets keyboard/headphone media keys.
    // IIDs and vtable order checked against the Windows SDK 10.0.26100 headers (windows.media.h,
    // systemmediatransportcontrolsinterop.h). Interop derives from IInspectable, so GetForWindow is slot 6.
    sealed class Smtc : IDisposable
    {
        static readonly Guid IID_Interop = new Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");
        static readonly Guid IID_Smtc = new Guid("99fa3ff4-1742-42a6-902e-087d41f965ec");
        static readonly Guid IID_VideoProps = new Guid("5609fdb1-5d2d-4872-8170-45dee5bc2f5c");
        internal static readonly Guid IID_Handler = new Guid("0557e996-7b23-5bae-aa81-ea0d671143a4");   // TypedEventHandler<SMTC, ButtonPressedEventArgs>

        // ISystemMediaTransportControls slots (IInspectable = 0..5)
        const int PutPlaybackStatus = 7, GetDisplayUpdater = 8, PutIsEnabled = 11, PutIsPlayEnabled = 13, PutIsStopEnabled = 15,
            PutIsPauseEnabled = 17, PutIsPreviousEnabled = 25, PutIsNextEnabled = 27, AddButtonPressed = 32, RemoveButtonPressed = 33;
        // ISystemMediaTransportControlsDisplayUpdater
        const int DuPutType = 7, DuGetVideoProperties = 13, DuClearAll = 16, DuUpdate = 17;
        // IVideoDisplayProperties
        const int VpPutTitle = 7;
        const int InteropGetForWindow = 6;

        public enum Status { Closed = 0, Changing = 1, Stopped = 2, Playing = 3, Paused = 4 }

        IntPtr smtc;
        long token;
        bool registered;
        SmtcHandler handler;
        Status lastStatus = (Status)(-1);
        string lastTitle;

        public bool Available => smtc != IntPtr.Zero;

        // null when Windows doesn't offer it (logged, never thrown)
        public static Smtc Create(IntPtr hwnd, SynchronizationContext ui, Action<SmtcButton> pressed)
        {
            var m = new Smtc();
            try
            {
                IntPtr cls = IntPtr.Zero, interop = IntPtr.Zero;
                try
                {
                    string name = "Windows.Media.SystemMediaTransportControls";
                    Check(WindowsCreateString(name, name.Length, out cls), "class name");
                    var iid = IID_Interop;
                    Check(RoGetActivationFactory(cls, ref iid, out interop), "interop factory");
                    var smtcIid = IID_Smtc;
                    Check(((GetForWindowFn)Fn(interop, InteropGetForWindow, typeof(GetForWindowFn)))(interop, hwnd, ref smtcIid, out m.smtc), "GetForWindow");
                }
                finally
                {
                    if (interop != IntPtr.Zero) Marshal.Release(interop);
                    if (cls != IntPtr.Zero) WindowsDeleteString(cls);
                }
                m.SetBool(PutIsEnabled, true);
                m.SetBool(PutIsPlayEnabled, true);
                m.SetBool(PutIsPauseEnabled, true);
                m.SetBool(PutIsStopEnabled, true);
                m.SetBool(PutIsNextEnabled, true);
                m.SetBool(PutIsPreviousEnabled, true);
                m.handler = SmtcHandler.Create(b => ui.Post(_ => Log.Safe(() => pressed((SmtcButton)b)), null));
                Check(((AddHandlerFn)Fn(m.smtc, AddButtonPressed, typeof(AddHandlerFn)))(m.smtc, m.handler.Pointer, out m.token), "add_ButtonPressed");
                m.registered = true;
                m.SetStatus(Status.Closed);
                return m;
            }
            catch (Exception ex)
            {
                Log.Note("Windows media controls unavailable: " + ex.Message);
                m.Dispose();
                return null;
            }
        }

        public void SetStatus(Status st)
        {
            if (smtc == IntPtr.Zero || st == lastStatus) return;
            try { Check(((PutIntFn)Fn(smtc, PutPlaybackStatus, typeof(PutIntFn)))(smtc, (int)st), "PlaybackStatus"); lastStatus = st; }
            catch (Exception ex) { Log.Note(ex.Message); }
        }

        // title in Windows' media flyout and Echoa (type Video)
        public void SetTitle(string title)
        {
            if (smtc == IntPtr.Zero || title == lastTitle) return;
            IntPtr du = IntPtr.Zero, vp = IntPtr.Zero, h = IntPtr.Zero;
            try
            {
                Check(((GetPtrFn)Fn(smtc, GetDisplayUpdater, typeof(GetPtrFn)))(smtc, out du), "DisplayUpdater");
                if (string.IsNullOrEmpty(title))
                    Check(((NoArgFn)Fn(du, DuClearAll, typeof(NoArgFn)))(du), "ClearAll");
                else
                {
                    Check(((PutIntFn)Fn(du, DuPutType, typeof(PutIntFn)))(du, 2), "Type");   // MediaPlaybackType.Video
                    Check(((GetPtrFn)Fn(du, DuGetVideoProperties, typeof(GetPtrFn)))(du, out vp), "VideoProperties");
                    Check(WindowsCreateString(title, title.Length, out h), "title");
                    Check(((PutPtrFn)Fn(vp, VpPutTitle, typeof(PutPtrFn)))(vp, h), "Title");
                }
                Check(((NoArgFn)Fn(du, DuUpdate, typeof(NoArgFn)))(du), "Update");
                lastTitle = title;
            }
            catch (Exception ex) { Log.Note(ex.Message); }
            finally
            {
                if (h != IntPtr.Zero) WindowsDeleteString(h);
                if (vp != IntPtr.Zero) Marshal.Release(vp);
                if (du != IntPtr.Zero) Marshal.Release(du);
            }
        }

        // what Windows should show for a player state (pure, tested)
        public static Status StatusFor(PlayState s) =>
            !s.HasFile ? Status.Closed : s.Eof ? Status.Stopped : s.Paused ? Status.Paused : Status.Playing;

        void SetBool(int slot, bool v) => Check(((PutIntFn)Fn(smtc, slot, typeof(PutIntFn)))(smtc, v ? 1 : 0), "slot " + slot);

        public void Dispose()
        {
            try
            {
                if (smtc != IntPtr.Zero)
                {
                    if (registered) ((RemoveHandlerFn)Fn(smtc, RemoveButtonPressed, typeof(RemoveHandlerFn)))(smtc, token);
                    try { ((PutIntFn)Fn(smtc, PutPlaybackStatus, typeof(PutIntFn)))(smtc, (int)Status.Closed); } catch { }
                    try { ((PutIntFn)Fn(smtc, PutIsEnabled, typeof(PutIntFn)))(smtc, 0); } catch { }
                    Marshal.Release(smtc);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            smtc = IntPtr.Zero;
            registered = false;
        }

        // ---------------------------------------------------------------- raw WinRT
        static Delegate Fn(IntPtr obj, int slot, Type t) => Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size), t);
        static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException(what + " failed (0x" + hr.ToString("X8") + ")"); }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetForWindowFn(IntPtr self, IntPtr hwnd, ref Guid riid, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PutIntFn(IntPtr self, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PutPtrFn(IntPtr self, IntPtr v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetPtrFn(IntPtr self, out IntPtr v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int NoArgFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddHandlerFn(IntPtr self, IntPtr handler, out long token);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int RemoveHandlerFn(IntPtr self, long token);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int len, out IntPtr h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr cls, ref Guid iid, out IntPtr factory);
    }

    // A hand-built COM object for TypedEventHandler<SystemMediaTransportControls, ButtonPressedEventArgs>:
    // a vtable of QueryInterface / AddRef / Release / Invoke. It lives for the whole process (one per window).
    sealed class SmtcHandler
    {
        static readonly Guid IID_IUnknown = new Guid("00000000-0000-0000-c000-000000000046");
        static readonly Guid IID_IAgile = new Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
        const int ArgsGetButton = 6;   // ISystemMediaTransportControlsButtonPressedEventArgs.get_Button

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QIFn(IntPtr self, ref Guid iid, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint RefFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int InvokeFn(IntPtr self, IntPtr sender, IntPtr args);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetIntFn(IntPtr self, out int v);

        // kept alive here so the GC never collects what native code calls into
        static readonly System.Collections.Generic.List<object> keep = new System.Collections.Generic.List<object>();

        public IntPtr Pointer { get; private set; }
        Action<int> onButton;
        int refs = 1;

        public static SmtcHandler Create(Action<int> onButton)
        {
            var h = new SmtcHandler { onButton = onButton };
            QIFn qi = h.QueryInterface;
            RefFn add = self => (uint)Interlocked.Increment(ref h.refs);
            RefFn rel = self => (uint)Math.Max(1, Interlocked.Decrement(ref h.refs));   // never freed: process lifetime
            InvokeFn inv = h.Invoke;
            IntPtr vtbl = Marshal.AllocHGlobal(IntPtr.Size * 4);
            Marshal.WriteIntPtr(vtbl, 0, Marshal.GetFunctionPointerForDelegate(qi));
            Marshal.WriteIntPtr(vtbl, IntPtr.Size, Marshal.GetFunctionPointerForDelegate(add));
            Marshal.WriteIntPtr(vtbl, IntPtr.Size * 2, Marshal.GetFunctionPointerForDelegate(rel));
            Marshal.WriteIntPtr(vtbl, IntPtr.Size * 3, Marshal.GetFunctionPointerForDelegate(inv));
            IntPtr obj = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(obj, vtbl);
            h.Pointer = obj;
            lock (keep) keep.AddRange(new object[] { h, qi, add, rel, inv });
            return h;
        }

        // pure decision, tested: which interfaces this object answers to
        public static bool Answers(Guid iid) => iid == IID_IUnknown || iid == IID_IAgile || iid == Smtc.IID_Handler;

        int QueryInterface(IntPtr self, ref Guid iid, out IntPtr obj)
        {
            if (Answers(iid)) { obj = self; Interlocked.Increment(ref refs); return 0; }
            obj = IntPtr.Zero;
            return unchecked((int)0x80004002);   // E_NOINTERFACE
        }

        int Invoke(IntPtr self, IntPtr sender, IntPtr args)
        {
            try
            {
                if (args == IntPtr.Zero) return 0;
                var get = (GetIntFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(args), ArgsGetButton * IntPtr.Size), typeof(GetIntFn));
                if (get(args, out int button) >= 0) onButton?.Invoke(button);
            }
            catch (Exception ex) { Log.Crash(ex); }
            return 0;
        }
    }
}
