using System.IO;

namespace Blend
{
    // How a Movies & Series download is named and filed, whichever way it arrives (a direct or debrid link, or a
    // torrent file streamed through the engine): "Movie Title (2024).mkv", or "Show Title S01E05.mkv" inside a
    // folder named for the show. Pure, so the same rule serves Stream & download and Download. The extension
    // comes from the real file when it is known, else from the link, else .mkv.
    static class MediaNaming
    {
        public static string FileName(string cleanTitle, string sourceFileName, string url, string fallbackExt = ".mkv")
        {
            // a "/" or "\\" in a title ("AC/DC") is part of the name here, not a folder: the file-name cleaner would cut it off
            string stem = (cleanTitle ?? "").Replace('/', ' ').Replace('\\', ' ').Trim();
            // a title that already carries a video extension (a name made earlier) keeps it but never doubles it
            string own = Path.GetExtension(stem);
            bool ownIsVideo = own.Length > 1 && StreamDownloader.NormalizeExtension(own, ".mkv") == own.ToLowerInvariant();
            if (ownIsVideo) stem = stem.Substring(0, stem.Length - own.Length).TrimEnd();
            string ext = StreamDownloader.InferExtension(sourceFileName, null,
                ownIsVideo ? own.ToLowerInvariant() : StreamDownloader.InferExtension(url, null, fallbackExt));
            if (stem.Length == 0 && !string.IsNullOrWhiteSpace(sourceFileName))
                stem = Path.GetFileNameWithoutExtension(StreamDownloader.SanitizeFileName(sourceFileName, ext));
            return StreamDownloader.SanitizeFileName(stem + ext, ext);
        }

        // series episodes go together under the show's name; movies sit in the downloads folder itself
        public static string Folder(string showName)
        {
            string clean = DownloadManager.SanitizeFolderName(showName);
            return clean.Length == 0 ? null : clean;
        }

        // the subfolder a pick is saved in. A Movies & Series pick is filed by Folder() only (one episode or one
        // movie is saved, never a folder named after the whole torrent); everything else keeps its old rule:
        // a multi-video pack gets its own folder.
        public static string Subfolder(bool movieOrSeriesPick, string packFolderName, bool multiVideo, string packTitle)
        {
            if (movieOrSeriesPick) return Folder(packFolderName);
            return multiVideo ? (!string.IsNullOrWhiteSpace(packFolderName) ? packFolderName : packTitle) : packFolderName;
        }
    }
}
