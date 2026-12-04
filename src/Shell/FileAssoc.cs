using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Blend
{
    // "Register as video player": per-user (HKCU only, no admin). Blend shows up in Open with and in
    // Settings > Default apps; Windows 11 then lets him pick it (apps can't set themselves as the default).
    // Unregister removes exactly what Register wrote.
    static class FileAssoc
    {
        public const string ProgId = "Blend.Video", AppName = "Blend";
        // everything lives under HKCU\<Root>; tests point it at Software\Blend-Sandbox
        public static string Root = @"Software";

        static string Classes => Root + @"\Classes";
        static string CapabilitiesPath => Root + @"\" + AppName + @"\Capabilities";
        static string ExeKey(string exe) => Classes + @"\Applications\" + System.IO.Path.GetFileName(exe);

        public static bool IsRegistered()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(Root + @"\RegisteredApplications")) return k?.GetValue(AppName) != null; }
            catch { return false; }
        }

        public static void Register(string exe)
        {
            string open = "\"" + exe + "\" \"%1\"";
            var hk = Registry.CurrentUser;
            using (var p = hk.CreateSubKey(Classes + @"\" + ProgId))
            {
                p.SetValue("", "Video (Blend)");
                p.SetValue("FriendlyTypeName", "Video (Blend)");
                using (var i = p.CreateSubKey("DefaultIcon")) i.SetValue("", "\"" + exe + "\",0");
                using (var c = p.CreateSubKey(@"shell\open\command")) c.SetValue("", open);
            }
            using (var a = hk.CreateSubKey(ExeKey(exe)))
            {
                a.SetValue("FriendlyAppName", AppName);
                using (var c = a.CreateSubKey(@"shell\open\command")) c.SetValue("", open);
                using (var t = a.CreateSubKey("SupportedTypes")) foreach (var ext in FolderList.VideoExts) t.SetValue(ext, "");
            }
            using (var cap = hk.CreateSubKey(CapabilitiesPath))
            {
                cap.SetValue("ApplicationName", AppName);
                cap.SetValue("ApplicationDescription", "Fast, minimal video player");
                cap.SetValue("ApplicationIcon", "\"" + exe + "\",0");
                using (var fa = cap.CreateSubKey("FileAssociations")) foreach (var ext in FolderList.VideoExts) fa.SetValue(ext, ProgId);
            }
            foreach (var ext in FolderList.VideoExts)
                using (var o = hk.CreateSubKey(Classes + @"\" + ext + @"\OpenWithProgids")) o.SetValue(ProgId, new byte[0], RegistryValueKind.None);
            using (var r = hk.CreateSubKey(Root + @"\RegisteredApplications")) r.SetValue(AppName, CapabilitiesPath);
            Notify();
        }

        public static void Unregister(string exe)
        {
            var hk = Registry.CurrentUser;
            DeleteTree(Classes + @"\" + ProgId);
            DeleteTree(ExeKey(exe));
            DeleteTree(CapabilitiesPath);
            DeleteIfEmpty(Root + @"\" + AppName);
            foreach (var ext in FolderList.VideoExts)
            {
                try
                {
                    using (var o = hk.OpenSubKey(Classes + @"\" + ext + @"\OpenWithProgids", true))
                        if (o != null && o.GetValueNames().Contains(ProgId)) o.DeleteValue(ProgId, false);
                    DeleteIfEmpty(Classes + @"\" + ext + @"\OpenWithProgids");
                    DeleteIfEmpty(Classes + @"\" + ext);
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
            try { using (var r = hk.OpenSubKey(Root + @"\RegisteredApplications", true)) r?.DeleteValue(AppName, false); } catch { }
            Notify();
        }

        // Windows 11's Default apps page for Blend, where he can pick it for each type
        public static void OpenDefaultApps()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + AppName) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        static void DeleteTree(string path) { try { Registry.CurrentUser.DeleteSubKeyTree(path, false); } catch (Exception ex) { Log.Crash(ex); } }

        static void DeleteIfEmpty(string path)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(path))
                    if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0) return;
                Registry.CurrentUser.DeleteSubKey(path, false);
            }
            catch { }
        }

        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);
        static void Notify()
        {
            if (Root != "Software") return;   // sandboxed: don't poke Explorer
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }   // SHCNE_ASSOCCHANGED
        }
    }
}
