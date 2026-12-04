using System;
using System.Globalization;

namespace Blend
{
    // Handles seekbar dragging (pure over IPlayer, tested): throttles live preview seeks during drag,
    // does an exact seek on release, and silences audio while scrubbing a paused video (restoring exact
    // mute and volume afterwards).
    sealed class SeekScrubber
    {
        public const int ThrottleMs = 60;

        bool savedMuted;
        string savedVolume;
        long lastSeekMs;
        double lastFrac;

        public bool Active { get; private set; }
        public bool MutedForScrub { get; private set; }

        static double Clamp01(double f) => double.IsNaN(f) ? 0 : Math.Max(0, Math.Min(1, f));

        public void Begin(IPlayer player, double fraction, long nowMs)
        {
            if (player == null) return;
            Active = true;
            lastFrac = Clamp01(fraction);
            lastSeekMs = nowMs;

            bool paused = player.Get("pause") == "yes" || player.State.Paused || player.State.Eof;
            if (paused && !MutedForScrub)
            {
                string muteProp = player.Get("mute");
                savedMuted = muteProp != null ? muteProp == "yes" : player.State.Muted;
                savedVolume = player.Get("volume") ?? player.State.Volume.ToString("0.###", CultureInfo.InvariantCulture);
                MutedForScrub = true;
                player.Set("mute", "yes");
                player.Set("volume", "0");
            }

            if (player.State.Duration > 0)
                SeekSeconds(player, lastFrac, false);
        }

        public void Move(IPlayer player, double fraction, long nowMs)
        {
            if (!Active || player == null) return;
            lastFrac = Clamp01(fraction);
            if (nowMs - lastSeekMs < ThrottleMs) return;
            lastSeekMs = nowMs;
            if (player.State.Duration > 0)
                SeekSeconds(player, lastFrac, false);
        }

        public void End(IPlayer player, double fraction)
        {
            if (!Active) return;
            Active = false;
            lastFrac = Clamp01(fraction);
            if (player != null)
            {
                if (player.State.Duration > 0)
                    SeekSeconds(player, lastFrac, true);
                RestoreAudio(player);
            }
            else
            {
                MutedForScrub = false;
            }
        }

        public void Cancel(IPlayer player)
        {
            if (!Active && !MutedForScrub) return;
            Active = false;
            if (player != null) RestoreAudio(player);
            else MutedForScrub = false;
        }

        void RestoreAudio(IPlayer player)
        {
            if (!MutedForScrub) return;
            MutedForScrub = false;
            if (savedVolume != null) player.Set("volume", savedVolume);
            player.Set("mute", savedMuted ? "yes" : "no");
        }

        static void SeekSeconds(IPlayer player, double fraction, bool exact)
        {
            double dur = player.State.Duration;
            if (dur <= 0) return;
            double sec = Math.Max(0, Math.Min(dur, fraction * dur));
            player.Command("seek", sec.ToString("0.###", CultureInfo.InvariantCulture), exact ? "absolute+exact" : "absolute+keyframes");
        }
    }
}
