using System;
using System.Collections.Specialized;
using System.IO;

namespace Blend
{
    // The Downloads right-click menu's "Open file location" and "Copy file". The real clipboard is never touched.
    static partial class Test
    {
        static void BlendFileActions_()
        {
            Eq("/select,\"C:\\My Videos\\Show - 01.mkv\"", FileActions.ExplorerSelectArguments(@"C:\My Videos\Show - 01.mkv"), "spaces are quoted");
            Eq("/select,\"D:\\A, B & (C) %x% [1080p]\\ep.mkv\"", FileActions.ExplorerSelectArguments(@"D:\A, B & (C) %x% [1080p]\ep.mkv"), "commas, & and brackets stay inside the quotes");
            Eq("/select,\"C:\\Shows\\Season 1\"", FileActions.ExplorerSelectArguments("C:\\Shows\\Season 1\\"), "a folder's trailing slash is dropped");
            Eq("/select,\"D:\\\"", FileActions.ExplorerSelectArguments(@"D:\"), "a drive root keeps its slash");
            Eq("/select,\"C:\\a.mkv /e\"", FileActions.ExplorerSelectArguments("C:\\a.mkv\" /e"), "a stray quote cannot end the argument");

            int sets = 0;
            Action<StringCollection> count = _ => sets++;
            foreach (var bad in new[] { null, "", "   ", Path.Combine(sandbox, "no-such-file.mkv"), "C:\\bad|<>path" })
                Ok(!FileActions.CopyToClipboard(bad, count), "nothing to copy: " + (bad ?? "(null)"));
            Eq(0, sets, "the clipboard is left alone when there is nothing to copy");

            string dir = Path.Combine(sandbox, "copy me [1]");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "Show - 01 & more.mkv");
            File.WriteAllText(file, "x");
            string got = null;
            Ok(FileActions.CopyToClipboard(file, f => got = f[0]) && got == file, "a file is copied as itself");
            Ok(FileActions.CopyToClipboard(dir, f => got = f[0]) && got == dir, "a folder is copied as itself");

            int tries = 0;
            Ok(FileActions.CopyToClipboard(file, _ => { if (++tries < 3) throw new InvalidOperationException("busy"); }) && tries == 3, "a busy clipboard is tried again");
            Ok(!FileActions.CopyToClipboard(file, _ => throw new InvalidOperationException("busy")), "a clipboard that stays busy reports failure");
        }
    }
}
