using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // --exit: ask every running Blend window to close (Minibar's Stop), then leave
            if (args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
            {
                if (Native.WM_EXIT != 0)
                {
                    foreach (var h in Native.FindAllMain()) Native.PostMessage(h, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero);
                    Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero);
                }
                return 0;
            }
            // --rename "<folder>": Explorer's folder right-click entry, its own small window (works beside an open Blend)
            int ri = Array.FindIndex(args, a => a.Equals("--rename", StringComparison.OrdinalIgnoreCase));
            if (ri >= 0) return RenameFolder(ri + 1 < args.Length ? args[ri + 1] : null);
            string file = args.FirstOrDefault(a => !a.StartsWith("--") && (TorrEngine.IsMagnet(a) || File.Exists(a)));
            if (file != null && !TorrEngine.IsMagnet(file)) file = Path.GetFullPath(file);

            var st = Settings.Load();
            Mutex mutex = null;
            try
            {
                if (!st.NewWindow)
                {
                    mutex = new Mutex(true, "Blend.SingleInstance.v1", out bool first);
                    if (!first)
                    {
                        // one Blend window: a second launch hands its file to the running one
                        for (int i = 0; i < 20; i++)
                        {
                            IntPtr h = Native.FindMain();
                            if (h != IntPtr.Zero)
                            {
                                if (file != null) Native.SendOpen(h, file);
                                else { Native.AllowSetForegroundWindow(-1); Native.SetForegroundWindow(h); }
                                return 0;
                            }
                            Thread.Sleep(150);   // the first one may still be starting
                        }
                        return 0;
                    }
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Startup.PrepareUiThread();
                AppUpdater.CleanupOldExe();
                try
                {
                    // a sandboxed run (tests, trials) never writes the real registry
                    if (Paths.Sandbox == null || FileAssoc.Root != "Software") Log.Safe(() => FileAssoc.AutoRegister(st, Application.ExecutablePath));
                    // keep the folder menu pointing at this Blend.exe if it was moved
                    if (st.FolderMenu && (Paths.Sandbox == null || FileAssoc.Root != "Software")) Log.Safe(() => FileAssoc.SetFolderMenu(Application.ExecutablePath, true));
                    Theme.SetMode(Theme.ParseMode(st.Theme));
                    if (Theme.TryHex(st.Accent, out var accent)) Theme.SetAccent(accent);
                    Motion.SmoothUi = st.SmoothUi;
                    Log.Safe(() => Doh.Apply(st));          // encrypted DNS, before anything goes online
                    JumpListGuard.ClearSoon(1500);          // taskbar right-click menu: no Recent list for Blend
                    Application.Run(new MainForm(st, file));
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    BlendDialog.Show(null, "Blend couldn't start: " + ex.Message + "\n\nDetails are in " + Paths.CrashLog, "Blend");
                    return 1;
                }
                finally { KeepAwake.Set(false); JumpListGuard.Clear(); }
            }
            finally { mutex?.Dispose(); }
            return 0;
        }

        static int RenameFolder(string folder)
        {
            var st = Settings.Load();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Startup.PrepareUiThread();
            Theme.SetMode(Theme.ParseMode(st.Theme));
            if (Theme.TryHex(st.Accent, out var accent)) Theme.SetAccent(accent);
            Motion.SmoothUi = st.SmoothUi;
            try
            {
                // "Blend.exe --rename" with no folder: ask for one
                if (string.IsNullOrWhiteSpace(folder))
                {
                    if ((folder = FolderPicker.Pick(null, "Pick the folder with the episodes", st.LastFolder)) == null) return 0;
                    st.LastFolder = folder;
                    st.Save();
                }
                if (!Directory.Exists(folder))
                { BlendDialog.Show(null, "That folder can't be found.", "Blend"); return 1; }
                folder = Path.GetFullPath(folder);
                if (EpisodeRename.Videos(folder).Count == 0)
                { BlendDialog.Show(null, "There are no video files in " + folder + ".", "Blend"); return 0; }
                var resume = new ResumeStore();
                resume.Load(Paths.Resume);
                var svc = new AniSkipService(Paths.AniSkip) { Folders = new AnimeFolderStore(Paths.AnimeFolders) };
                using (var f = new AnimePickerForm(Dpi.Primary, svc, st, folder, PickerMode.Rename) { StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true, Moved = resume.MovePath })
                    Application.Run(f);
                return 0;
            }
            catch (Exception ex) { Log.Crash(ex); BlendDialog.Show(null, "Blend couldn't open the rename window: " + ex.Message, "Blend"); return 1; }
        }
    }
}
