using System;
using System.IO;

namespace Blend
{
    static class Log
    {
        static readonly object gate = new object();

        public static void Crash(Exception ex) { if (ex != null) Write(ex.ToString()); }

        public static void Note(string text) { if (!string.IsNullOrEmpty(text)) Write(text); }

        static void Write(string text)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Paths.Dir);
                    var fi = new FileInfo(Paths.CrashLog);
                    if (fi.Exists && fi.Length > 1024 * 1024) File.Delete(Paths.CrashLog);
                    File.AppendAllText(Paths.CrashLog, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + text + "\r\n\r\n");
                }
            }
            catch { }
        }

        // run a UI callback without ever taking the app down
        public static void Safe(Action a)
        {
            try { a(); } catch (Exception ex) { Crash(ex); }
        }
    }
}
