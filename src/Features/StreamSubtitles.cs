using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // what a Movies & Series pick already knows about the video, so the subtitle lookup needs no guessing from its name
    sealed class StreamMediaId
    {
        public string ImdbId;
        public bool IsSeries;
        public int? Season, Episode;
    }

    // Opt-in (Settings > Subtitles): a stream with no subtitle in your language gets the best match from OpenSubtitles (no key).
    // Everything here except FindAsync is pure and tested.
    static class StreamSubtitles
    {
        public sealed class Found
        {
            public string Path;      // the downloaded file, already UTF-8
            public string Lang;      // "ar", "en", ...
        }

        // the languages wanted, best first: the preferred subtitle language, else the online subtitle filter. Empty = any language.
        public static List<string[]> WantedLanguages(string subLang, string onlineFilter)
        {
            if (!string.IsNullOrWhiteSpace(subLang)) return Languages.Groups(subLang);
            var filter = OnlineSubtitles.ParseLangFilter(onlineFilter);
            return filter == OnlineSubLangFilter.All ? new List<string[]>() : Languages.Groups(OnlineSubtitles.LangFilterKey(filter));
        }

        // no when subtitles are off, or the video already has dialogue subtitles in a wanted language (signs-only tracks don't count)
        public static bool ShouldLookUp(bool subtitlesOff, IEnumerable<MediaTrack> tracks, List<string[]> wanted)
        {
            if (subtitlesOff) return false;
            var subs = (tracks ?? Enumerable.Empty<MediaTrack>()).Where(t => t.Type == "sub" && !TrackPicker.IsSignsOnly(t)).ToList();
            if (wanted == null || wanted.Count == 0) return subs.Count == 0;
            return !subs.Any(t => wanted.Any(g => Languages.Matches(t, g)));
        }

        static int Rank(string lang, List<string[]> wanted)
        {
            string code = OnlineSubtitles.NormalizeLangCode(lang);
            if (wanted == null || wanted.Count == 0) return code == "en" ? 0 : code == "ar" ? 1 : 2;
            for (int i = 0; i < wanted.Count; i++)
                if (wanted[i].Any(c => OnlineSubtitles.NormalizeLangCode(c) == code)) return i;
            return -1;
        }

        // the best language first, then a release that matches the video's, then one without hearing-impaired notes
        public static OnlineSubItem PickTop(IEnumerable<OnlineSubItem> items, List<string[]> wanted, string videoName) =>
            (items ?? Enumerable.Empty<OnlineSubItem>())
                .Where(i => Rank(i.LangCode, wanted) >= 0)
                .OrderBy(i => Rank(i.LangCode, wanted))
                .ThenBy(i => OnlineSubtitles.IsReleaseTagMatch(videoName, i.ReleaseName) ? 0 : 1)
                .ThenBy(i => i.HearingImpaired ? 1 : 0)
                .FirstOrDefault();

        static string Words(string s) =>
            Regex.Replace(Regex.Replace((s ?? "").ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[^\p{L}\p{Nd}]+", " "), @"\s+", " ").Trim();

        // The catalog entry for a name read off a file. Only a title that is the same, or starts with the whole name, is trusted:
        // wrong subtitles are worse than none. A name with an episode number prefers a series; one without can only be a movie.
        public static OnlineSubTitleItem PickTitle(IEnumerable<OnlineSubTitleItem> titles, string videoName)
        {
            string query = Words(OnlineSubtitles.CleanTitleForSubSearch(videoName));
            if (query.Length == 0 || titles == null) return null;
            var meta = OnlineSubtitles.DetectVideoMeta(videoName);
            var year = Regex.Match(videoName ?? "", @"(?<!\d)(?:19|20)\d{2}(?!\d)");
            var near = titles.Select(t => new { Item = t, Name = Words(t.Title) })
                .Where(x => x.Name == query || x.Name.StartsWith(query + " ", StringComparison.Ordinal))
                .OrderBy(x => x.Name == query ? 0 : 1)
                .ThenBy(x => year.Success && x.Item.Year == year.Value ? 0 : 1)
                .Select(x => x.Item).ToList();
            if (meta.Episode.HasValue)
            {
                var series = near.FirstOrDefault(t => t.Type == "Series");
                if (series != null || meta.Season.HasValue) return series;
            }
            return near.FirstOrDefault(t => t.Type != "Series");
        }

        // null when nothing suitable was found or the server couldn't be reached. Nothing here is logged: names and addresses stay private.
        public static async Task<Found> FindAsync(string videoName, StreamMediaId media, List<string[]> wanted, bool hideHi, CancellationToken ct)
        {
            string imdb;
            bool series;
            int? season, episode;
            if (media?.ImdbId != null && media.ImdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                imdb = media.ImdbId; series = media.IsSeries; season = media.Season; episode = media.Episode;
            }
            else
            {
                string query = OnlineSubtitles.CleanTitleForSubSearch(videoName);
                if (query.Length == 0) return null;
                var search = await OnlineSubtitles.SearchOpenSubtitlesTitlesAsync(query, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var title = PickTitle(search.Titles, videoName);
                if (title == null) return null;
                var meta = OnlineSubtitles.DetectVideoMeta(videoName);
                imdb = title.Id; series = title.Type == "Series"; season = meta.Season; episode = meta.Episode;
            }
            if (series && !episode.HasValue) return null;
            var list = await OnlineSubtitles.ListOpenSubtitlesAsync(imdb, series, season, episode, OnlineSubLangFilter.All, hideHi, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var best = PickTop(list.Subtitles, wanted, videoName);
            if (best == null) return null;
            // (Windows-1256 Arabic is turned into UTF-8 on the way)
            var got = await OnlineSubtitles.DownloadAndExtractAsync(best, null, videoName, ct, series ? episode : null).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return got.Ok ? new Found { Path = got.ExtractedPath, Lang = best.LangCode } : null;
        }
    }
}
