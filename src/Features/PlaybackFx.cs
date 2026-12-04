using System;
using System.Globalization;

namespace Blend
{
    // Pure playback speed cycle helper (tested): exact 0.05 increments using integer ticks
    // from 1.05x up to 5.00x (wrapping to 1.00x), plus reverse stepping down to 1.00x.
    static class PlaybackSpeed
    {
        public const double Normal = 1.0, FirstStep = 1.05, Max = 5.0, Step = 0.05;
        public const int MinTicks = 20, FirstTicks = 21, MaxTicks = 100;

        public static double FromTicks(int ticks) => Math.Round(ticks * Step, 2, MidpointRounding.AwayFromZero);

        public static double StepForward(double current)
        {
            if (double.IsNaN(current) || current < FirstStep - 1e-6) return FirstStep;
            int t = (int)Math.Round(current * 20.0, MidpointRounding.AwayFromZero);
            if (t >= MaxTicks) return Normal;
            return FromTicks(t + 1);
        }

        public static double StepBackward(double current)
        {
            if (double.IsNaN(current) || current <= Normal + 1e-6) return Normal;
            if (current > Max + 1e-6) return Max;
            int t = (int)Math.Ceiling(current * 20.0 - 1e-6) - 1;
            return FromTicks(Math.Max(MinTicks, Math.Min(MaxTicks, t)));
        }

        public static string MpvValue(double speed) =>
            Math.Round(speed, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture);

        public static string Format(double speed) => MpvValue(speed) + "x";
    }

    // Smooth motion (mpv display-resample + interpolation) and Dialogue boost (labelled dynaudnorm audio filter).
    static class SmoothMotion
    {
        public static void Apply(IPlayer player, bool on)
        {
            if (player == null) return;
            if (on)
            {
                player.Set("video-sync", "display-resample");
                player.Set("interpolation", "yes");
                player.Set("tscale", "oversample");
            }
            else
            {
                player.Set("interpolation", "no");
                player.Set("video-sync", "audio");
                player.Set("tscale", "mitchell");
            }
        }
    }

    // The five picture controls, each an mpv video equalizer property from -100 to 100 with 0 leaving the video alone.
    // They sit in the renderer next to Anime4K and Smooth motion, so they combine with both.
    static class PictureAdjust
    {
        public const int Min = -100, Max = 100;

        // the mpv property names, which are also the settings.ini keys
        public static readonly string[] Names = { "brightness", "contrast", "saturation", "gamma", "hue" };

        public static int Clamp(int v) => Math.Max(Min, Math.Min(Max, v));

        public static string Format(int v) => (v > 0 ? "+" : "") + v.ToString(CultureInfo.InvariantCulture);

        public static int Get(Settings st, string name)
        {
            switch (name)
            {
                case "brightness": return st.Brightness;
                case "contrast": return st.Contrast;
                case "saturation": return st.Saturation;
                case "gamma": return st.Gamma;
                case "hue": return st.Hue;
                default: return 0;
            }
        }

        public static void Set(Settings st, string name, int value)
        {
            value = Clamp(value);
            switch (name)
            {
                case "brightness": st.Brightness = value; break;
                case "contrast": st.Contrast = value; break;
                case "saturation": st.Saturation = value; break;
                case "gamma": st.Gamma = value; break;
                case "hue": st.Hue = value; break;
            }
        }

        public static bool IsDefault(Settings st) => Array.TrueForAll(Names, n => Get(st, n) == 0);

        public static void Reset(Settings st) { foreach (var n in Names) Set(st, n, 0); }

        // all five as one string, to tell whether anything changed
        public static string Signature(Settings st) => string.Join(",", Array.ConvertAll(Names, n => Get(st, n).ToString(CultureInfo.InvariantCulture)));

        public static void Apply(IPlayer player, Settings st)
        {
            if (player == null) return;
            foreach (var n in Names) player.Set(n, Get(st, n).ToString(CultureInfo.InvariantCulture));
        }
    }

    static class DialogueBoost
    {
        public const string FilterLabel = "@blendboost";
        public const string FilterSpec = "@blendboost:dynaudnorm=f=250:g=15";

        public static void Apply(IPlayer player, bool on)
        {
            if (player == null) return;
            if (on) player.Command("af", "add", FilterSpec);
            else player.Command("af", "remove", FilterLabel);
        }
    }
}
