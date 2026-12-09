using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Blend
{
    // The picture sizes a video offers (an HLS master playlist lists one video track per variant), as rows for the Quality menu.
    // Switching sets mpv's "vid", which changes the variant being played without reloading the file.
    static class Quality
    {
        // the real video tracks with a known size, biggest first; cover art in an audio file is not a quality
        public static List<MediaTrack> Choices(IEnumerable<MediaTrack> tracks) =>
            (tracks ?? new MediaTrack[0]).Where(t => t != null && t.Type == "video" && !t.AlbumArt && t.Height > 0)
                .OrderByDescending(t => t.Height).ThenByDescending(t => t.Bitrate).ToList();

        public static string Label(MediaTrack t) =>
            t.Height > 0 ? t.Height.ToString(CultureInfo.InvariantCulture) + "p" : !string.IsNullOrEmpty(t.Title) ? t.Title : "Video " + t.Id.ToString(CultureInfo.InvariantCulture);

        // "1920x1080 · 4.2 Mbps": what tells two variants of the same height apart
        public static string Detail(MediaTrack t)
        {
            var parts = new List<string>();
            if (t.Width > 0 && t.Height > 0) parts.Add(t.Width.ToString(CultureInfo.InvariantCulture) + "x" + t.Height.ToString(CultureInfo.InvariantCulture));
            if (t.Bitrate > 0) parts.Add((t.Bitrate / 1000000.0).ToString("0.#", CultureInfo.InvariantCulture) + " Mbps");
            return string.Join(" \u00B7 ", parts);
        }
    }
}
