using System;
using System.IO;

namespace Blend
{
    // Where Blend keeps its things. BLEND_DATA (tests, trial runs) moves all of it into that folder.
    static class Paths
    {
        public static string Sandbox => Environment.GetEnvironmentVariable("BLEND_DATA") is string d && d.Trim().Length > 0 ? d : null;
        public static string Dir => Sandbox ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blend");
        public static string Tools => Path.Combine(Dir, "tools");
        public static string Settings => Path.Combine(Dir, "settings.ini");
        public static string Resume => Path.Combine(Dir, "resume.ini");
        public static string Recent => Path.Combine(Dir, "recent.ini");
        public static string RecentThumbs => Sandbox != null
            ? Path.Combine(Sandbox, "recent-thumbs")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blend", "recent-thumbs");
        public static string Originals => Sandbox != null
            ? Path.Combine(Sandbox, "originals")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blend", "originals");
        public static string AniSkip => Path.Combine(Dir, "aniskip.ini");
        public static string SubOffsets => Path.Combine(Dir, "suboffsets.ini");
        public static string AnimeFolders => Path.Combine(Dir, "animefolders.ini");
        public static string FolderPosters => Path.Combine(Dir, "folderposters.ini");      // folder name -> cover address, from AniList
        public static string RenameUndo => Path.Combine(Dir, "rename-undo.txt");
        public static string StreamHistory => Path.Combine(Dir, "stream-history.json");
        public static string Trackers => Path.Combine(Dir, "trackers.dat");
        public static string TrackQueue => Path.Combine(Dir, "trackqueue.ini");
        public static string EditAudio => Path.Combine(Dir, "editaudio.ini");
        public static string CrashLog => Path.Combine(Dir, "crash.log");
        public static string Sources => Path.Combine(Dir, "sources");        // the .json source files the user imported
        public static string WebView => Path.Combine(Dir, "webview");        // the Sources tab's browser profile
        public static string LibMpv => Path.Combine(Tools, "libmpv-2.dll");
        public static string Shaders => Path.Combine(Tools, "anime4k");
        public static string TorrServer => Path.Combine(Tools, "torrserver.exe");
        // finished "Copy clip" files wait here to be pasted
        public static string Clips => Sandbox != null ? Path.Combine(Sandbox, "clips") : Path.Combine(Path.GetTempPath(), "Blend", "clips");
    }
}
