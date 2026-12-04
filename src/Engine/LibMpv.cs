using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Blend
{
    // libmpv client API, P/Invoke only. The dll lives in %APPDATA%\Blend\tools and is loaded by full path first,
    // so the [DllImport("libmpv-2.dll")] calls below bind to that already-loaded module.
    static class LibMpv
    {
        const string Dll = "libmpv-2.dll";

        public const int EvNone = 0, EvShutdown = 1, EvLog = 2, EvCommandReply = 4, EvStartFile = 6, EvEndFile = 7, EvFileLoaded = 8,
            EvClientMessage = 16, EvVideoReconfig = 17, EvSeek = 20, EvPlaybackRestart = 21, EvPropertyChange = 22;
        public const int FmtNone = 0, FmtString = 1, FmtFlag = 3, FmtInt64 = 4, FmtDouble = 5, FmtNode = 6, FmtNodeArray = 7, FmtNodeMap = 8, FmtByteArray = 9;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        static IntPtr module;

        // true when the dll could be loaded (from the tools folder)
        public static bool Load(string path, out string error)
        {
            error = null;
            if (module != IntPtr.Zero) return true;
            if (!Environment.Is64BitProcess) { error = "Blend needs 64-bit Windows"; return false; }
            module = LoadLibraryEx(path, IntPtr.Zero, 0x00000008);   // LOAD_WITH_ALTERED_SEARCH_PATH
            if (module == IntPtr.Zero) { error = "couldn't load libmpv (error " + Marshal.GetLastWin32Error() + ")"; return false; }
            return true;
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr mpv_create();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int mpv_initialize(IntPtr ctx);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_terminate_destroy(IntPtr ctx);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_observe_property(IntPtr ctx, ulong reply, byte[] name, int format);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_command(IntPtr ctx, IntPtr argv);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_command_async(IntPtr ctx, ulong replyUserdata, IntPtr argv);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int mpv_command_ret(IntPtr ctx, IntPtr argv, IntPtr result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void mpv_free_node_contents(IntPtr node);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_free(IntPtr data);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void mpv_wakeup(IntPtr ctx);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mpv_error_string(int error);

        public static byte[] U8(string s) => s == null ? null : Encoding.UTF8.GetBytes(s + "\0");

        public static string FromU8(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            int n = 0;
            while (Marshal.ReadByte(p, n) != 0) n++;
            var b = new byte[n];
            Marshal.Copy(p, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        public static string Error(int code) { try { return FromU8(mpv_error_string(code)); } catch { return "error " + code; } }

        public static int SetOption(IntPtr ctx, string name, string value) => mpv_set_option_string(ctx, U8(name), U8(value));
        public static int SetProperty(IntPtr ctx, string name, string value) => mpv_set_property_string(ctx, U8(name), U8(value));
        public static int Observe(IntPtr ctx, ulong id, string name, int format) => mpv_observe_property(ctx, id, U8(name), format);

        public static string GetProperty(IntPtr ctx, string name)
        {
            IntPtr p = mpv_get_property_string(ctx, U8(name));
            if (p == IntPtr.Zero) return null;
            try { return FromU8(p); } finally { mpv_free(p); }
        }

        // argv as a NULL-terminated array of UTF-8 strings, freed after the call
        static IntPtr Argv(string[] args, out IntPtr[] parts)
        {
            parts = new IntPtr[args.Length];
            IntPtr arr = Marshal.AllocHGlobal(IntPtr.Size * (args.Length + 1));
            for (int i = 0; i < args.Length; i++)
            {
                var b = U8(args[i] ?? "");
                parts[i] = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, parts[i], b.Length);
                Marshal.WriteIntPtr(arr, i * IntPtr.Size, parts[i]);
            }
            Marshal.WriteIntPtr(arr, args.Length * IntPtr.Size, IntPtr.Zero);
            return arr;
        }

        static void FreeArgv(IntPtr arr, IntPtr[] parts)
        {
            foreach (var p in parts) Marshal.FreeHGlobal(p);
            Marshal.FreeHGlobal(arr);
        }

        public static int Command(IntPtr ctx, string[] args)
        {
            IntPtr arr = Argv(args, out var parts);
            try { return mpv_command(ctx, arr); } finally { FreeArgv(arr, parts); }
        }

        public static int CommandAsync(IntPtr ctx, ulong replyId, string[] args)
        {
            IntPtr arr = Argv(args, out var parts);
            try { return mpv_command_async(ctx, replyId, arr); } finally { FreeArgv(arr, parts); }
        }

        // command with a node result (screenshot-raw); the callback reads the node before it is freed
        public static int CommandRet<T>(IntPtr ctx, string[] args, Func<IntPtr, T> read, out T value)
        {
            value = default(T);
            IntPtr arr = Argv(args, out var parts);
            IntPtr node = Marshal.AllocHGlobal(16);
            try
            {
                for (int i = 0; i < 16; i++) Marshal.WriteByte(node, i, 0);
                int r = mpv_command_ret(ctx, arr, node);
                if (r < 0) return r;
                try { value = read(node); } finally { mpv_free_node_contents(node); }
                return r;
            }
            finally { Marshal.FreeHGlobal(node); FreeArgv(arr, parts); }
        }
    }

    // reading mpv_node values (x64 layout: 8-byte union, then int format)
    static class MpvNode
    {
        public static int Format(IntPtr node) => Marshal.ReadInt32(node, 8);

        public static object Value(IntPtr node)
        {
            switch (Format(node))
            {
                case LibMpv.FmtString: return LibMpv.FromU8(Marshal.ReadIntPtr(node));
                case LibMpv.FmtFlag: return Marshal.ReadInt32(node) != 0;
                case LibMpv.FmtInt64: return Marshal.ReadInt64(node);
                case LibMpv.FmtDouble: return BitConverter.Int64BitsToDouble(Marshal.ReadInt64(node));
                case LibMpv.FmtByteArray:
                    {
                        IntPtr ba = Marshal.ReadIntPtr(node);
                        IntPtr data = Marshal.ReadIntPtr(ba);
                        long size = Marshal.ReadInt64(ba, IntPtr.Size);
                        if (data == IntPtr.Zero || size <= 0 || size > int.MaxValue) return new byte[0];
                        var b = new byte[size];
                        Marshal.Copy(data, b, 0, (int)size);
                        return b;
                    }
                default: return null;
            }
        }

        // a node map's entry by key (mpv_node_list: int num; mpv_node *values; char **keys)
        public static IntPtr MapGet(IntPtr node, string key)
        {
            if (Format(node) != LibMpv.FmtNodeMap) return IntPtr.Zero;
            IntPtr list = Marshal.ReadIntPtr(node);
            if (list == IntPtr.Zero) return IntPtr.Zero;
            int num = Marshal.ReadInt32(list);
            IntPtr values = Marshal.ReadIntPtr(list, IntPtr.Size);
            IntPtr keys = Marshal.ReadIntPtr(list, IntPtr.Size * 2);
            for (int i = 0; i < num; i++)
                if (LibMpv.FromU8(Marshal.ReadIntPtr(keys, i * IntPtr.Size)) == key) return values + i * 16;
            return IntPtr.Zero;
        }

        public static long Long(IntPtr map, string key) => MapGet(map, key) is IntPtr p && p != IntPtr.Zero && Value(p) is long l ? l : 0;
    }
}
