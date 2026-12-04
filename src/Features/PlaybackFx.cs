namespace Blend
{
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
