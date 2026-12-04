using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    // tiny GitHub release reader: no JSON library, just the download URLs
    static class GitHubRelease
    {
        public const string MpvApi = "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest";
        public const string Anime4KZip = "https://github.com/bloc97/Anime4K/releases/download/v4.0.1/Anime4K_v4.0.zip";
        public const string FfmpegZip = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

        // plain x86_64 dev build (not v3, not aarch64/i686), so older CPUs work too
        public static readonly Regex MpvAsset = new Regex(@"/mpv-dev-x86_64-\d{8}-git-[0-9a-f]+\.7z$", RegexOptions.IgnoreCase);

        public static string[] Urls(string json) =>
            Regex.Matches(json ?? "", "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value.Replace("\\/", "/")).ToArray();

        public static string Pick(string json, Regex asset) => Urls(json).FirstOrDefault(u => asset.IsMatch(u));
    }
}
