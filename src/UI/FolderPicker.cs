using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // Explorer's own "Select Folder" window (IFileOpenDialog with pick-folders): address bar, quick access, search.
    // .NET Framework's FolderBrowserDialog is the old tree, so it is only the fallback if the modern one fails.
    static class FolderPicker
    {
        public static Func<string, string, string> TestPick { get; set; }   // tests: (title, start) -> the folder "picked", or null

        public static string Pick(IWin32Window owner, string title, string start)
        {
            if (TestPick != null) return TestPick(title, start);
            try
            {
                return PickModern(owner?.Handle ?? IntPtr.Zero, title, start);
            }
            catch (Exception ex) { Log.Note("folder picker: modern dialog failed, using the old one: " + ex.Message); }
            using (var d = new FolderBrowserDialog { Description = title, ShowNewFolderButton = false })
            {
                if (Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog(owner) == DialogResult.OK && Directory.Exists(d.SelectedPath) ? d.SelectedPath : null;
            }
        }

        const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
        const int ERROR_CANCELLED = unchecked((int)0x800704C7);
        const uint SIGDN_FILESYSPATH = 0x80058000;

        // the dialog with the pick-folders option set, not shown: tests check the COM layout with it
        internal static uint ModernOptionsForTest()
        {
            var d = (IFileDialog)new FileOpenDialogCom();
            try { d.GetOptions(out uint o); d.SetOptions(o | FOS_PICKFOLDERS); d.GetOptions(out o); return o; }
            finally { Marshal.ReleaseComObject(d); }
        }

        static string PickModern(IntPtr owner, string title, string start)
        {
            var d = (IFileDialog)new FileOpenDialogCom();
            try
            {
                d.GetOptions(out uint o);
                d.SetOptions(o | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                if (!string.IsNullOrEmpty(title)) d.SetTitle(title);
                if (Directory.Exists(start))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out IShellItem at) == 0 && at != null)
                    {
                        try { d.SetFolder(at); }
                        finally { Marshal.ReleaseComObject(at); }
                    }
                }
                int hr = d.Show(owner);
                if (hr == ERROR_CANCELLED) return null;
                Marshal.ThrowExceptionForHR(hr);
                d.GetResult(out IShellItem item);
                if (item == null) return null;
                try
                {
                    item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p);
                    try { return Marshal.PtrToStringUni(p); }
                    finally { Marshal.FreeCoTaskMem(p); }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally { Marshal.ReleaseComObject(d); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogCom { }

        // vtable order matters: only the methods up to GetResult are declared, in Windows' order
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, out IntPtr name);
            void GetAttributes(uint mask, out uint attribs);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
