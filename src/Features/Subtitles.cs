using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace Blend
{
    // How plain subtitles (.srt / .vtt) look. Styled .ASS keeps its own typesetting unless ForceAss is on.
    sealed class SubtitleStyle
    {
        public const string DefaultFont = "sans-serif", DefaultColor = "#FFFFFF";
        public const int DefaultSize = 44, DefaultPosition = 100, MinSize = 16, MaxSize = 96, MinPosition = 40, MaxPosition = 150;
        public const double DefaultOutline = 2, DefaultShadow = 0, MaxEdge = 8;

        public string Font = DefaultFont;
        public int Size = DefaultSize;                  // pixels at a 720p-high window
        public int Position = DefaultPosition;          // mpv sub-pos: 100 = normal, higher sits lower (into the black bar)
        public string Color = DefaultColor;             // #RRGGBB
        public double Outline = DefaultOutline, Shadow = DefaultShadow;
        public bool Box;                                // translucent box behind the text
        public bool ForceAss;                           // off: .ASS signs and typesetting stay untouched

        public void Reset()
        {
            Font = DefaultFont; Size = DefaultSize; Position = DefaultPosition; Color = DefaultColor;
            Outline = DefaultOutline; Shadow = DefaultShadow; Box = false; ForceAss = false;
        }

        public bool IsDefault => Font == DefaultFont && Size == DefaultSize && Position == DefaultPosition && Color == DefaultColor
            && Outline == DefaultOutline && Shadow == DefaultShadow && !Box && !ForceAss;

        public void Clamp()
        {
            if (string.IsNullOrWhiteSpace(Font)) Font = DefaultFont;
            Size = Math.Max(MinSize, Math.Min(MaxSize, Size));
            Position = Math.Max(MinPosition, Math.Min(MaxPosition, Position));
            Outline = double.IsNaN(Outline) ? DefaultOutline : Math.Max(0, Math.Min(MaxEdge, Outline));
            Shadow = double.IsNaN(Shadow) ? DefaultShadow : Math.Max(0, Math.Min(MaxEdge, Shadow));
            if (!Theme.TryHex(Color, out var c)) Color = DefaultColor; else Color = Theme.Hex(c);
        }
    }

    static class Subtitles
    {
        public const string BoxColor = "#8C000000", ShadowColor = "#C0000000";   // #AARRGGBB
        public const double BoxPadding = 4;

        public static readonly Color[] TextColors =
        {
            Color.FromArgb(255, 255, 255), Color.FromArgb(255, 233, 107), Color.FromArgb(255, 196, 120), Color.FromArgb(150, 232, 150),
            Color.FromArgb(150, 220, 255), Color.FromArgb(255, 170, 210), Color.FromArgb(205, 185, 255), Color.FromArgb(190, 190, 190),
        };

        public static string PositionText(int position) => position == 100 ? "Normal" : position > 100 ? "Lower " + (position - 100) : "Higher " + (100 - position);
        public static string EdgeText(double size) => size <= 0 ? "None" : size.ToString("0.#", CultureInfo.InvariantCulture);
        public static string FontText(string font) => font == SubtitleStyle.DefaultFont ? "Default" : font;

        static string[] fontNames;

        // installed font families, for the font pickers
        public static string[] FontNames()
        {
            if (fontNames != null) return fontNames;
            try
            {
                using (var c = new InstalledFontCollection())
                    fontNames = c.Families.Select(f => f.Name).Where(n => n.Length > 0 && n[0] != '@').Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            catch (Exception ex) { Log.Crash(ex); fontNames = new string[0]; }
            return fontNames;
        }

        // the mpv properties for a style (pure, tested). assTrack = the picked subtitle track is styled .ASS
        public static List<KeyValuePair<string, string>> Properties(SubtitleStyle s, bool assTrack)
        {
            var list = new List<KeyValuePair<string, string>>();
            void Add(string k, string v) => list.Add(new KeyValuePair<string, string>(k, v));
            string N(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
            Add("sub-ass-override", s.ForceAss ? "force" : "no");
            Add("sub-ass-force-margins", s.ForceAss ? "yes" : "no");
            Add("sub-use-margins", "yes");
            Add("sub-font", s.Font);
            Add("sub-font-size", N(s.Size));
            Add("sub-color", s.Color);
            Add("sub-outline-color", "#000000");
            Add("sub-outline-size", N(s.Outline));
            Add("sub-border-style", s.Box ? "background-box" : "outline-and-shadow");
            Add("sub-back-color", s.Box ? BoxColor : ShadowColor);          // background box and shadow share this colour
            Add("sub-shadow-offset", N(s.Box ? Math.Max(BoxPadding, s.Shadow) : s.Shadow));
            // mpv applies sub-pos to .ASS too, which would drag signs out of place: leave those alone unless forced
            Add("sub-pos", N(assTrack && !s.ForceAss ? SubtitleStyle.DefaultPosition : s.Position));
            return list;
        }

        public static bool AssSelected(PlayState st)
        {
            lock (st) return st.Tracks.Any(t => t.Type == "sub" && t.Selected && t.IsAss);
        }

        public static void Apply(IPlayer p, SubtitleStyle s)
        {
            foreach (var kv in Properties(s, AssSelected(p.State))) p.Set(kv.Key, kv.Value);
        }

        // ---------------------------------------------------------------- sync
        public static double Delay(IPlayer p, string prop) =>
            double.TryParse(p.Get(prop), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

        // step and round to the step, so ten taps up and ten down land exactly on zero
        public static double Nudge(IPlayer p, string prop, double step)
        {
            double v = Math.Round((Delay(p, prop) + step) * 1000) / 1000;
            p.Set(prop, v.ToString("0.###", CultureInfo.InvariantCulture));
            return v;
        }

        public static void ResetDelay(IPlayer p, string prop) => p.Set(prop, "0");

        public static string SubDelayText(double sec) => Math.Abs(sec) < 0.0005 ? "0.0s" : (sec > 0 ? "+" : "") + sec.ToString("0.0##", CultureInfo.InvariantCulture) + "s";
        public static string AudioDelayText(double sec) => Math.Abs(sec) < 0.0005 ? "0ms" : (sec > 0 ? "+" : "") + Math.Round(sec * 1000).ToString(CultureInfo.InvariantCulture) + "ms";
    }

    // Preferred audio / subtitle languages: what Settings offers, and the ISO 639 codes each one answers to
    static class Languages
    {
        public static readonly KeyValuePair<string, string>[] All =
        {
            L("Auto", ""), L("English", "eng,en"), L("Japanese", "jpn,ja"), L("Arabic", "ara,ar"), L("Chinese", "chi,zho,zh"),
            L("Dutch", "dut,nld,nl"), L("French", "fre,fra,fr"), L("German", "ger,deu,de"), L("Hindi", "hin,hi"), L("Indonesian", "ind,id"),
            L("Italian", "ita,it"), L("Korean", "kor,ko"), L("Polish", "pol,pl"), L("Portuguese", "por,pt"), L("Russian", "rus,ru"),
            L("Spanish", "spa,es"), L("Thai", "tha,th"), L("Turkish", "tur,tr"), L("Vietnamese", "vie,vi"),
        };

        static KeyValuePair<string, string> L(string name, string codes) => new KeyValuePair<string, string>(name, codes);

        // the shown name for a saved value (a hand-edited list in settings.ini shows as itself)
        public static string Name(string codes)
        {
            codes = (codes ?? "").Trim();
            foreach (var l in All) if (l.Value.Equals(codes, StringComparison.OrdinalIgnoreCase)) return l.Key;
            return codes;
        }

        // the name of a track's language tag ("jpn" -> "Japanese"), or the tag itself
        public static string ForTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            string t = tag.Split('-', '_')[0].ToLowerInvariant();
            foreach (var l in All) if (l.Value.Length > 0 && l.Value.Split(',').Contains(t)) return l.Key;
            return tag;
        }

        // a saved list ("eng,en", or a hand-edited "ara,eng") as languages in order of preference, each with all its codes
        public static List<string[]> Groups(string codes)
        {
            var groups = new List<string[]>();
            foreach (var raw in (codes ?? "").Split(','))
            {
                string code = raw.Trim().ToLowerInvariant();
                if (code.Length == 0 || groups.Any(g => g.Contains(code))) continue;
                var known = All.Select(l => l.Value.Split(',')).FirstOrDefault(g => g.Contains(code));
                groups.Add(known ?? new[] { code });
            }
            return groups;
        }

        // is the track in this language: by its tag ("jpn", "ja", "en-US"), or by its title when it has no tag
        public static bool Matches(MediaTrack t, string[] group)
        {
            string tag = (t.Lang ?? "").Split('-', '_')[0].Trim().ToLowerInvariant();
            if (tag.Length > 0 && tag != "und") return group.Contains(tag);
            var name = All.FirstOrDefault(l => l.Value.Length > 0 && l.Value.Split(',').SequenceEqual(group)).Key;
            return name != null && (t.Title ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void Apply(IPlayer p, WatchMode mode, string audio, string subs)
        {
            p.Set("alang", TrackPicker.AudioList(mode, audio));
            p.Set("slang", TrackPicker.SubList(mode, subs));
        }

        // "Japanese" + "AAC, default" for a track row
        public static string TrackName(MediaTrack t)
        {
            string lang = ForTag(t.Lang);
            if (!string.IsNullOrWhiteSpace(t.Title)) return lang != null && t.Title.IndexOf(lang, StringComparison.OrdinalIgnoreCase) < 0 ? lang + ", " + t.Title : t.Title;
            return lang ?? "Track " + t.Id;
        }

        public static string TrackDetail(MediaTrack t)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(t.Codec)) parts.Add(CodecName(t.Codec));
            if (t.External) parts.Add("file");
            else if (t.Forced) parts.Add("forced");
            return string.Join(", ", parts);
        }

        static string CodecName(string c)
        {
            switch (c.ToLowerInvariant())
            {
                case "subrip": return "SRT";
                case "webvtt": return "VTT";
                case "hdmv_pgs_subtitle": return "PGS";
                case "dvd_subtitle": return "VobSub";
                case "mov_text": return "text";
                default: return c.ToUpperInvariant();
            }
        }
    }
}
