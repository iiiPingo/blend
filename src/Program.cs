using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // --exit: ask a running Blend to close (Minibar's Stop), then leave
            if (args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
            {
                if (Native.WM_EXIT != 0) Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            string file = args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a));
            if (file != null) file = Path.GetFullPath(file);

            using (var mutex = new Mutex(true, "Blend.SingleInstance.v1", out bool first))
            {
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

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Application.ThreadException += (s, e) => Log.Crash(e.Exception);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Crash(e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (s, e) => { Log.Crash(e.Exception); e.SetObserved(); };
                try
                {
                    var st = Settings.Load();
                    Theme.SetMode(Theme.ParseMode(st.Theme));
                    if (Theme.TryHex(st.Accent, out var accent)) Theme.SetAccent(accent);
                    Application.Run(new MainForm(st, file));
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    MessageBox.Show("Blend couldn't start: " + ex.Message + "\n\nDetails are in " + Paths.CrashLog, "Blend", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                finally { KeepAwake.Set(false); }
            }
            return 0;
        }
    }
}
