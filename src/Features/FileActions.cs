using System;
using System.Collections.Specialized;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // "Open file location" and "Copy file" for the Downloads tab. Privacy: nothing here logs a path.
    static class FileActions
    {
        public static bool Exists(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return File.Exists(path) || Directory.Exists(path); }
            catch { return false; }
        }

        // explorer.exe wants /select, and then the whole path in quotes (spaces, commas, & and brackets are all fine inside them).
        // A Windows path cannot hold a quote, so any that turns up is dropped rather than allowed to end the argument early.
        public static string ExplorerSelectArguments(string path)
        {
            string p = (path ?? "").Replace("\"", "");
            if (p.Length > 3) p = p.TrimEnd('\\');
            return "/select,\"" + p + "\"";
        }

        // Puts the file or folder itself on the clipboard, so Ctrl+V pastes it. UI (STA) thread only.
        // setClipboard: tests pass their own, so they never touch the real clipboard.
        public static bool CopyToClipboard(string path, Action<StringCollection> setClipboard = null)
        {
            if (!Exists(path)) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var files = new StringCollection { Path.GetFullPath(path) };
                    if (setClipboard != null) setClipboard(files);
                    else Clipboard.SetFileDropList(files);
                    return true;
                }
                catch
                {
                    if (attempt < 2) Thread.Sleep(60);       // another app is holding the clipboard
                }
            }
            return false;
        }
    }
}
