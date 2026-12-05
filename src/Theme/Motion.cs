using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // Shared, zero-rest-cost animation engine for Blend.
    // Runs a single UI timer ONLY while at least one animation is active, stops itself the moment
    // all animations finish (0% CPU at rest during playback), respects Windows "Animation effects"
    // (SPI_GETCLIENTAREAANIMATION), and continues seamlessly from the current value when retargeted mid-way.
    static class Motion
    {
        public const double HoverMs = 120;
        public const double PressMs = 80;
        public const double PopupMs = 160;
        public const double BarInMs = 160;
        public const double BarOutMs = 150;
        public const double SlideMs = 200;

        const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint uiAction, uint uiParam, [MarshalAs(UnmanagedType.Bool)] out bool pvParam, uint fWinIni);

        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly List<Entry> entries = new List<Entry>();
        static Timer timer;
        static bool ticking;
        static bool cachedAnimEnabled = true;
        static long lastAnimCheckMs = -10000;

        /// <summary>Optional test override for Windows "Animation effects".</summary>
        public static bool? AnimationsEnabledOverride { get; set; }

        public static bool AnimationsEnabled
        {
            get
            {
                if (AnimationsEnabledOverride.HasValue) return AnimationsEnabledOverride.Value;
                long now = clock.ElapsedMilliseconds;
                if (now - lastAnimCheckMs >= 2000)
                {
                    lastAnimCheckMs = now;
                    try
                    {
                        if (Environment.OSVersion.Platform == PlatformID.Win32NT &&
                            SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool on, 0))
                            cachedAnimEnabled = on;
                        else
                            cachedAnimEnabled = true;
                    }
                    catch { cachedAnimEnabled = true; }
                }
                return cachedAnimEnabled;
            }
        }

        public static int ActiveCount => entries.Count;
        public static bool TimerRunning => timer != null && timer.Enabled;

        // ---------------------------------------------------------------- easing & interpolation
        public static float Clamp01(float t) => t <= 0f ? 0f : t >= 1f ? 1f : t;

        /// <summary>Cubic ease-out (default for hover, press, fades).</summary>
        public static float EaseOut(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>Cubic ease-in-out (for elements that move: toggles, sliding indicators, slides).</summary>
        public static float EaseInOut(float t)
        {
            t = Clamp01(t);
            return t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) * 0.5f;
        }

        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static double Lerp(double a, double b, double t) => a + (b - a) * t;

        public static Color Lerp(Color a, Color b, float t)
        {
            t = Clamp01(t);
            int ca = ClampByte((int)Math.Round(a.A + (b.A - a.A) * t));
            int cr = ClampByte((int)Math.Round(a.R + (b.R - a.R) * t));
            int cg = ClampByte((int)Math.Round(a.G + (b.G - a.G) * t));
            int cb = ClampByte((int)Math.Round(a.B + (b.B - a.B) * t));
            return Color.FromArgb(ca, cr, cg, cb);
        }

        static int ClampByte(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        // ---------------------------------------------------------------- animation scheduling
        sealed class Entry
        {
            public object Owner;
            public string Key;
            public float From, To, Current;
            public double StartMs, DurationMs;
            public Func<float, float> Ease;
            public Action<float> Apply;
            public Action OnDone;
            public bool Removed;
        }

        /// <summary>
        /// Animates a scalar value for (owner, key) from <paramref name="current"/> to <paramref name="target"/>.
        /// If an animation for (owner, key) is already running, continues seamlessly from its current value.
        /// Snaps immediately when Windows Animation effects are off or the owner control is hidden/uncreated.
        /// </summary>
        public static void To(
            object owner,
            string key,
            float current,
            float target,
            double durationMs,
            Action<float> apply,
            Func<float, float> ease = null,
            Action onDone = null,
            bool allowHidden = false)
        {
            if (owner == null || apply == null) return;
            if (owner is Control ctrl)
            {
                if (ctrl.IsDisposed || ctrl.Disposing) { Cancel(owner); return; }
                if (!allowHidden && (!ctrl.IsHandleCreated || !ctrl.Visible))
                {
                    Cancel(owner, key);
                    apply(target);
                    onDone?.Invoke();
                    return;
                }
            }

            Entry existing = Find(owner, key);
            float startVal = existing != null ? existing.Current : current;

            if (!AnimationsEnabled || durationMs <= 0 || Math.Abs(target - startVal) < 0.0005f)
            {
                if (existing != null) RemoveEntry(existing);
                apply(target);
                onDone?.Invoke();
                StopIfIdle();
                return;
            }

            double now = clock.Elapsed.TotalMilliseconds;
            if (existing != null)
            {
                if (Math.Abs(existing.To - target) < 0.0005f)
                {
                    existing.Apply = apply;
                    existing.OnDone = onDone;
                    EnsureTimerStarted();
                    return;
                }
                existing.From = startVal;
                existing.To = target;
                existing.Current = startVal;
                existing.StartMs = now;
                existing.DurationMs = durationMs;
                existing.Ease = ease ?? EaseOut;
                existing.Apply = apply;
                existing.OnDone = onDone;
                existing.Removed = false;
            }
            else
            {
                entries.Add(new Entry
                {
                    Owner = owner,
                    Key = key ?? "",
                    From = startVal,
                    To = target,
                    Current = startVal,
                    StartMs = now,
                    DurationMs = durationMs,
                    Ease = ease ?? EaseOut,
                    Apply = apply,
                    OnDone = onDone,
                });
            }

            EnsureTimerStarted();
        }

        public static void Cancel(object owner)
        {
            if (owner == null) return;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(entries[i].Owner, owner))
                {
                    entries[i].Removed = true;
                    if (!ticking) entries.RemoveAt(i);
                }
            }
            if (!ticking) StopIfIdle();
        }

        public static void Cancel(object owner, string key)
        {
            if (owner == null) return;
            string k = key ?? "";
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(entries[i].Owner, owner) && string.Equals(entries[i].Key, k, StringComparison.Ordinal))
                {
                    entries[i].Removed = true;
                    if (!ticking) entries.RemoveAt(i);
                }
            }
            if (!ticking) StopIfIdle();
        }

        static Entry Find(object owner, string key)
        {
            string k = key ?? "";
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (!e.Removed && ReferenceEquals(e.Owner, owner) && string.Equals(e.Key, k, StringComparison.Ordinal))
                    return e;
            }
            return null;
        }

        static void RemoveEntry(Entry e)
        {
            e.Removed = true;
            if (!ticking) entries.Remove(e);
        }

        static void EnsureTimerStarted()
        {
            if (timer == null)
            {
                timer = new Timer { Interval = 15 };
                timer.Tick += (o, e) => Log.Safe(Tick);
            }
            if (!timer.Enabled) timer.Start();
        }

        static void StopIfIdle()
        {
            if (entries.Count == 0 && timer != null && timer.Enabled)
                timer.Stop();
        }

        static void Tick()
        {
            if (entries.Count == 0) { StopIfIdle(); return; }
            double now = clock.Elapsed.TotalMilliseconds;
            ticking = true;
            List<Action> completed = null;
            try
            {
                int count = entries.Count;
                for (int i = 0; i < count; i++)
                {
                    var e = entries[i];
                    if (e.Removed) continue;
                    if (e.Owner is Control ctrl && (ctrl.IsDisposed || ctrl.Disposing))
                    {
                        e.Removed = true;
                        continue;
                    }

                    double raw = (now - e.StartMs) / Math.Max(1.0, e.DurationMs);
                    if (raw >= 1.0)
                    {
                        e.Current = e.To;
                        e.Removed = true;
                        e.Apply(e.To);
                        if (e.OnDone != null)
                        {
                            if (completed == null) completed = new List<Action>();
                            completed.Add(e.OnDone);
                        }
                    }
                    else
                    {
                        float eased = e.Ease(Clamp01((float)raw));
                        e.Current = Lerp(e.From, e.To, eased);
                        e.Apply(e.Current);
                    }
                }
            }
            finally
            {
                ticking = false;
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    if (entries[i].Removed) entries.RemoveAt(i);
                }
                StopIfIdle();
            }

            if (completed != null)
            {
                for (int i = 0; i < completed.Count; i++)
                    Log.Safe(completed[i]);
            }
        }
    }
}
