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
