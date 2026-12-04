using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Error handling and the UI thread's message context. Kept apart from Program so the tests can run it.
    static class Startup
    {
        public static void PrepareUiThread()
        {
            // This comes first: Windows Forms refuses to change it once the thread owns any control, and the
            // synchronization context at the end creates one.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Crash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Crash(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (s, e) => { Log.Crash(e.Exception); e.SetObserved(); };
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }
    }
}
