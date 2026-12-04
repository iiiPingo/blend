using System;
using System.Globalization;

namespace Blend
{
    // Handles seekbar dragging (pure over IPlayer, tested):
    // - Sends at most one seek in flight at a time, always coalescing to the latest mouse position.
    // - Waits for mpv's seek completion (PlaybackRestart / seeking=no) before dispatching the next keyframe seek.
    // - Uses fast keyframe seeks while dragging and one exact seek on release.
    // - Silences audio during any scrub (paused or playing) and restores exact mute and volume afterwards.
    sealed class SeekScrubber
    {
        public const int ThrottleMs = 60;
        public const int SeekTimeoutMs = 1500;
        public const int SettleTimeoutMs = 1200;

        bool savedMuted;
        string savedVolume;
        bool seekInFlight;
        double? pendingFrac;
        long seekSentAtMs;
        long settleUntilMs;
        double lastFrac;

        public bool Active { get; private set; }
        public bool MutedForScrub { get; private set; }
        public bool SeekInFlight => seekInFlight;
        public bool Settling { get; private set; }

        static double Clamp01(double f) => double.IsNaN(f) ? 0 : Math.Max(0, Math.Min(1, f));

        public void Begin(IPlayer player, double fraction, long nowMs)
        {
            if (player == null) return;
            Active = true;
            Settling = false;
            pendingFrac = null;
            seekInFlight = false;
            lastFrac = Clamp01(fraction);

            if (!MutedForScrub)
            {
                // Use cached State so we never block the UI thread on synchronous mpv_get_property_string
                savedMuted = player.State.Muted;
                savedVolume = player.State.Volume.ToString("0.###", CultureInfo.InvariantCulture);
                MutedForScrub = true;
                player.Set("mute", "yes");
                player.Set("volume", "0");
            }

            if (player.State.Duration > 0)
                DispatchSeek(player, lastFrac, false, nowMs);
        }

        public void Move(IPlayer player, double fraction, long nowMs)
        {
            if (!Active || player == null) return;
            lastFrac = Clamp01(fraction);
            pendingFrac = lastFrac;

            if (seekInFlight)
            {
                // Safety fallback if mpv coalesced a seek to the same keyframe and emitted no restart event
                if (nowMs - seekSentAtMs < SeekTimeoutMs) return;
                seekInFlight = false;
            }

            if (nowMs - seekSentAtMs < ThrottleMs) return;
            if (player.State.Duration > 0 && pendingFrac.HasValue)
            {
                double target = pendingFrac.Value;
                pendingFrac = null;
                DispatchSeek(player, target, false, nowMs);
            }
        }

        public void OnSeekComplete(IPlayer player, long nowMs)
        {
            seekInFlight = false;
            if (Active)
            {
                if (player != null && player.State.Duration > 0 && pendingFrac.HasValue)
                {
                    double target = pendingFrac.Value;
                    pendingFrac = null;
                    DispatchSeek(player, target, false, nowMs);
                }
            }
            else if (Settling)
            {
                Settling = false;
            }
        }

        public void Tick(IPlayer player, long nowMs)
        {
            if (Active)
            {
                if (seekInFlight && nowMs - seekSentAtMs >= SeekTimeoutMs)
                    seekInFlight = false;
                if (!seekInFlight && pendingFrac.HasValue && nowMs - seekSentAtMs >= ThrottleMs && player != null && player.State.Duration > 0)
                {
                    double target = pendingFrac.Value;
                    pendingFrac = null;
                    DispatchSeek(player, target, false, nowMs);
                }
            }
            else if (Settling && nowMs >= settleUntilMs)
            {
                Settling = false;
            }
        }

        public void End(IPlayer player, double fraction, long nowMs = 0)
        {
            if (!Active) return;
            Active = false;
            pendingFrac = null;
            seekInFlight = false;
            lastFrac = Clamp01(fraction);
            if (player != null)
            {
                if (player.State.Duration > 0)
                {
                    Settling = true;
                    settleUntilMs = nowMs + SettleTimeoutMs;
                    SeekSeconds(player, lastFrac, true);
                }
                RestoreAudio(player);
            }
            else
            {
                MutedForScrub = false;
                Settling = false;
            }
        }

        public void Cancel(IPlayer player)
        {
            if (!Active && !MutedForScrub && !Settling) return;
            Active = false;
            pendingFrac = null;
            seekInFlight = false;
            Settling = false;
            if (player != null) RestoreAudio(player);
            else MutedForScrub = false;
        }

        void DispatchSeek(IPlayer player, double fraction, bool exact, long nowMs)
        {
            seekInFlight = true;
            seekSentAtMs = nowMs;
            SeekSeconds(player, fraction, exact);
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
