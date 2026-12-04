using System;
using System.Globalization;

namespace Blend
{
    // Live zoom into the picture (pure, tested). mpv's video-zoom is a power of two (0 = 100%, 1 = 200%), so the
    // steps are kept as a plain factor and turned into that. 50% to 400%, steps of about 10%, snapped to 5%.
    sealed class VideoZoom
    {
        public const double Min = 0.5, Max = 4, StepFactor = 1.1;

        public double Factor { get; private set; } = 1;
        public int Percent => (int)Math.Round(Factor * 100);
        public bool Zoomed => Math.Abs(Factor - 1) > 0.001;

        // one step in (dir > 0) or out; a wheel's notches step several at once. True when it changed.
        public bool Step(int dir)
        {
            if (dir == 0) return false;
            double f = Factor;
            for (int i = 0; i < Math.Abs(dir); i++) f = dir > 0 ? f * StepFactor : f / StepFactor;
            f = Math.Round(f * 20) / 20;                       // 5% steps read cleanly
            if (dir > 0 && f <= Factor) f = Factor + 0.05;
            if (dir < 0 && f >= Factor) f = Factor - 0.05;
            // passing 100% lands on it, so getting back to normal is easy
            if ((Factor < 1 && f > 1) || (Factor > 1 && f < 1)) f = 1;
            f = Math.Max(Min, Math.Min(Max, f));
            if (Math.Abs(f - Factor) < 1e-9) return false;
            Factor = f;
            return true;
        }

        public bool Reset() { bool was = Zoomed; Factor = 1; return was; }

        public string Mpv => (Math.Log(Factor) / Math.Log(2)).ToString("0.####", CultureInfo.InvariantCulture);
    }
}
