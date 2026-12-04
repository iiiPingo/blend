using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    enum WatchMode { Custom, Sub, Dub }

    sealed class TrackChoice
    {
        public MediaTrack Audio;       // null = leave the audio as it is
        public bool SetSubs;           // false = leave the subtitles as they are
        public MediaTrack Subs;        // with SetSubs: the track, or null for off
        public string Note;            // something worth a toast
    }

    // Picks the audio and subtitle track for a video from the preferred viewing mode (pure, tested).
    //   Sub:    original (Japanese) audio, full dialogue subtitles in your language
    //   Dub:    dubbed audio, signs and songs subtitles only, otherwise none
    //   Custom: your audio and subtitle languages, when the video has them
    static class TrackPicker
    {
        public const string Japanese = "jpn,ja", English = "eng,en";

        public static WatchMode ParseMode(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "sub": return WatchMode.Sub;
                case "dub": return WatchMode.Dub;
                default: return WatchMode.Custom;
            }
        }

        public static string ModeName(WatchMode m) => m == WatchMode.Sub ? "sub" : m == WatchMode.Dub ? "dub" : "custom";

        // what mpv is told before a file loads, so its first pick is already close
        public static string AudioList(WatchMode mode, string audio) => mode == WatchMode.Sub ? Japanese : mode == WatchMode.Dub ? Or(audio, English) : audio ?? "";
        public static string SubList(WatchMode mode, string subs) => mode == WatchMode.Custom ? subs ?? "" : Or(subs, English);

        static string Or(string codes, string fallback) => string.IsNullOrWhiteSpace(codes) ? fallback : codes;

        static readonly Regex Signs = new Regex(@"\b(signs?|songs?|forced|s\s*&\s*s)\b", RegexOptions.IgnoreCase);
        static readonly Regex Full = new Regex(@"\b(full|dialogue|dialog)\b", RegexOptions.IgnoreCase);
        static readonly Regex Extra = new Regex(@"commentary|descripti(ve|on)", RegexOptions.IgnoreCase);
        static readonly Regex Lesser = new Regex(@"\b(sdh|cc|dubtitles?|hearing)\b", RegexOptions.IgnoreCase);

        // a track that only translates signs and songs (or is flagged forced), not the dialogue
        public static bool IsSignsOnly(MediaTrack t)
        {
            string title = t.Title ?? "";
            if (Full.IsMatch(title)) return false;
            return t.Forced || Signs.IsMatch(title);
        }

        static bool IsExtra(MediaTrack t) => Extra.IsMatch(t.Title ?? "");
        static bool Untagged(MediaTrack t) => string.IsNullOrEmpty(t.Lang) || t.Lang.Equals("und", StringComparison.OrdinalIgnoreCase);

        static MediaTrack BestAudio(IEnumerable<MediaTrack> list) =>
            list.OrderBy(t => IsExtra(t) ? 1 : 0).ThenByDescending(t => t.Default).FirstOrDefault();

        static MediaTrack BestFull(IEnumerable<MediaTrack> list) =>
            list.Where(t => !IsSignsOnly(t) && !IsExtra(t))
                .OrderBy(t => Lesser.IsMatch(t.Title ?? "") ? 1 : 0)
                .ThenByDescending(t => t.IsAss)
                .ThenByDescending(t => Full.IsMatch(t.Title ?? ""))
                .ThenByDescending(t => t.Default)
                .FirstOrDefault();

        static MediaTrack BestSigns(IEnumerable<MediaTrack> list) =>
            list.Where(t => IsSignsOnly(t) && !IsExtra(t)).OrderByDescending(t => t.IsAss).ThenByDescending(t => t.Default).FirstOrDefault();

        // the tracks of the first preferred language that has what pick is looking for
        static MediaTrack InLanguages(List<MediaTrack> tracks, string codes, Func<IEnumerable<MediaTrack>, MediaTrack> pick)
        {
            foreach (var group in Languages.Groups(codes))
            {
                var t = pick(tracks.Where(x => Languages.Matches(x, group)));
                if (t != null) return t;
            }
            return null;
        }

        // the subtitle tracks that can run as the second one: any but the main one
        public static List<MediaTrack> SecondaryChoices(IEnumerable<MediaTrack> tracks) => tracks.Where(t => t.Type == "sub" && !t.Selected).ToList();

        // the track of a newly loaded video that matches the second subtitle picked before (never the main one);
        // null when the video doesn't have it
        public static MediaTrack SameSubtitle(MediaTrack wanted, IEnumerable<MediaTrack> tracks, int mainId)
        {
            if (wanted == null || tracks == null || (string.IsNullOrEmpty(wanted.Lang) && string.IsNullOrEmpty(wanted.Title))) return null;
            bool Same(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
            // an external file's title is its name, which changes with every episode: its language is enough
            bool anyTitle = wanted.External && !string.IsNullOrEmpty(wanted.Lang);
            return tracks.Where(t => t.Type == "sub" && t.Id != mainId && t.External == wanted.External && t.Forced == wanted.Forced
                    && Same(t.Lang, wanted.Lang) && (anyTitle || Same(t.Title, wanted.Title)))
                .OrderByDescending(t => t.Id == wanted.Id).FirstOrDefault();
        }

        public static TrackChoice Pick(WatchMode mode, string audioLang, string subLang, IList<MediaTrack> tracks)
        {
            var audio = tracks.Where(t => t.Type == "audio").ToList();
            var subs = tracks.Where(t => t.Type == "sub").ToList();
            switch (mode)
            {
                case WatchMode.Sub: return Subbed(Or(subLang, English), audio, subs);
                case WatchMode.Dub: return Dubbed(Or(audioLang, English), Or(subLang, English), audio, subs);
                default:
                    var c = new TrackChoice();
                    if (!string.IsNullOrWhiteSpace(audioLang)) c.Audio = InLanguages(audio, audioLang, BestAudio);
                    if (!string.IsNullOrWhiteSpace(subLang))
                    {
                        c.Subs = InLanguages(subs, subLang, BestFull) ?? InLanguages(subs, subLang, BestSigns);
                        c.SetSubs = c.Subs != null;
                    }
                    return c;
            }
        }

        static TrackChoice Subbed(string subLang, List<MediaTrack> audio, List<MediaTrack> subs)
        {
            var spoken = audio.Where(t => !IsExtra(t)).ToList();
            var c = new TrackChoice
            {
                Audio = InLanguages(spoken, Japanese, BestAudio)
                    ?? BestAudio(spoken.Where(t => (t.Title ?? "").IndexOf("original", StringComparison.OrdinalIgnoreCase) >= 0))
                    ?? BestAudio(spoken),
            };
            // full dialogue in your language, then an unlabelled one, then English; signs only when nothing better exists
            c.Subs = InLanguages(subs, subLang, BestFull)
                ?? BestFull(subs.Where(Untagged))
                ?? InLanguages(subs, English, BestFull)
                ?? InLanguages(subs, subLang, BestSigns);
            c.SetSubs = c.Subs != null;
            return c;
        }

        static TrackChoice Dubbed(string dubLang, string subLang, List<MediaTrack> audio, List<MediaTrack> subs)
        {
            var dub = InLanguages(audio.Where(t => !IsExtra(t)).ToList(), dubLang, BestAudio);
            if (dub == null)
            {
                // no dub to listen to: watch it subbed, so it can still be followed
                var c = Subbed(subLang, audio, subs);
                if (audio.Count > 0 && c.Subs != null) c.Note = "No " + Languages.Name(dubLang) + " dub, using subtitles";
                return c;
            }
            return new TrackChoice
            {
                Audio = dub,
                SetSubs = true,
                Subs = InLanguages(subs, subLang, BestSigns) ?? InLanguages(subs, dubLang, BestSigns) ?? BestSigns(subs.Where(Untagged)),
            };
        }
    }
}
