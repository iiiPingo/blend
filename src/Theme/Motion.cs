using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    /// <summary>
    /// Analytical damped harmonic oscillator solver (value + velocity) with dt clamping.
    /// Unconditionally stable at any frame rate, preserves momentum on mid-flight retargeting,
    /// and settles cleanly to exact Target with zero steady-state drift.
    /// </summary>
    sealed class SpringFloat
    {
        public float Value { get; private set; }
        public float Velocity { get; private set; }
        public float Target { get; private set; }
        public float NaturalFreq { get; set; }
        public float DampingRatio { get; set; }
        public float Epsilon { get; set; }

        public SpringFloat(float initial = 0f, float naturalFreq = 32f, float dampingRatio = 0.86f, float epsilon = 0.001f)
        {
            Value = initial;
            Target = initial;
            Velocity = 0f;
            NaturalFreq = Math.Max(1f, naturalFreq);
            DampingRatio = Math.Max(0.1f, dampingRatio);
            Epsilon = Math.Max(1e-5f, epsilon);
        }

        public static SpringFloat Snappy(float initial = 0f, float epsilon = 0.001f) =>
            new SpringFloat(initial, 36f, 0.88f, epsilon);

        public static SpringFloat Responsive(float initial = 0f, float epsilon = 0.001f) =>
            new SpringFloat(initial, 30f, 0.85f, epsilon);

        public static SpringFloat CriticallyDamped(float initial = 0f, float epsilon = 0.001f) =>
            new SpringFloat(initial, 32f, 1.0f, epsilon);

        public bool IsAtRest
        {
            get
            {
                float tol = EffectiveEpsilon();
                return Math.Abs(Target - Value) <= tol && Math.Abs(Velocity) <= tol * NaturalFreq;
            }
        }

        float EffectiveEpsilon() => Math.Max(Epsilon, Math.Abs(Target) * 1e-5f);

        public void Snap(float value)
        {
            Value = value;
            Target = value;
            Velocity = 0f;
        }

        public void NudgeVelocity(float dv)
        {
            Velocity += dv;
        }

        public void SetTarget(float target)
        {
            Target = target;
        }

        /// <summary>
        /// Advances the spring by <paramref name="dtSeconds"/> (clamped to [0, 0.05]s).
        /// Returns true while still in motion, false once settled to exact Target.
        /// </summary>
        public bool Step(float dtSeconds)
        {
            if (float.IsNaN(Value) || float.IsInfinity(Value)) { Value = Target; Velocity = 0f; return false; }
            if (float.IsNaN(Velocity) || float.IsInfinity(Velocity)) Velocity = 0f;

            float dt = dtSeconds <= 0f ? 0f : dtSeconds > 0.05f ? 0.05f : dtSeconds;
            float w = Math.Max(1f, NaturalFreq);
            float z = Math.Max(0.1f, DampingRatio);
            float x0 = Value - Target;
            float v0 = Velocity;
            float tol = EffectiveEpsilon();

            if (Math.Abs(x0) <= tol && Math.Abs(v0) <= tol * w)
            {
                Value = Target;
                Velocity = 0f;
                return false;
            }

            if (dt <= 0f) return true;

            double xNew, vNew;
            if (z < 0.9999f)
            {
                double wd = w * Math.Sqrt(1.0 - z * z);
                double env = Math.Exp(-z * w * dt);
                double c = Math.Cos(wd * dt);
                double s = Math.Sin(wd * dt);
                double a = x0;
                double b = (v0 + z * w * x0) / wd;
                xNew = Target + env * (a * c + b * s);
                vNew = env * ((b * wd - z * w * a) * c - (a * wd + z * w * b) * s);
            }
            else if (z <= 1.0001f)
            {
                double env = Math.Exp(-w * dt);
                double a = x0;
                double b = v0 + w * x0;
                xNew = Target + env * (a + b * dt);
                vNew = env * (b - w * (a + b * dt));
            }
            else
            {
                double r = w * Math.Sqrt(z * z - 1.0);
                double l1 = -z * w + r;
                double l2 = -z * w - r;
                double c2 = (v0 - l1 * x0) / (l2 - l1);
                double c1 = x0 - c2;
                double e1 = Math.Exp(l1 * dt);
                double e2 = Math.Exp(l2 * dt);
                xNew = Target + c1 * e1 + c2 * e2;
                vNew = c1 * l1 * e1 + c2 * l2 * e2;
            }

            Value = (float)xNew;
            Velocity = (float)vNew;

            if (Math.Abs(Target - Value) <= tol && Math.Abs(Velocity) <= tol * w)
            {
                Value = Target;
                Velocity = 0f;
                return false;
            }
            return true;
        }
    }

    // Shared, zero-rest-cost 120fps animation & spring physics engine for Blend.
    // Runs a single ~8ms UI timer + paired timeBeginPeriod(1) ONLY while at least one animation is active,
    // immediately stopping the timer and calling timeEndPeriod(1) the instant active count hits 0 (0% CPU at rest).
    // Respects Windows "Animation effects" (SPI_GETCLIENTAREAANIMATION) and redirects smoothly mid-flight.
    static class Motion
    {
        public const double HoverMs = 140;
        public const double PressMs = 85;
        public const double PopupMs = 215;
        public const double BarInMs = 210;
        public const double BarOutMs = 230;
        public const double SlideMs = 220;

        const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint uiAction, uint uiParam, [MarshalAs(UnmanagedType.Bool)] out bool pvParam, uint fWinIni);

        [DllImport("winmm.dll")]
        static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        static extern uint timeEndPeriod(uint uPeriod);

        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly List<Entry> entries = new List<Entry>();
        static Timer timer;
        static bool ticking;
        static bool highResActive;
        static int highResBalance;
        static double lastTickMs;
        static bool cachedAnimEnabled = true;
        static long lastAnimCheckMs = -10000;

        static Motion()
        {
            AppDomain.CurrentDomain.ProcessExit += (o, e) => ReleaseHighResPeriod();
            Application.ApplicationExit += (o, e) => ReleaseHighResPeriod();
        }

        /// <summary>Optional test override for Windows "Animation effects".</summary>
        public static bool? AnimationsEnabledOverride { get; set; }

        static bool smoothUi = true;

        /// <summary>The "Smooth UI" setting. Turning it off lands everything that is moving on its target at once.</summary>
        public static bool SmoothUi
        {
            get => smoothUi;
            set
            {
                if (smoothUi == value) return;
                smoothUi = value;
                if (!value) FlushAll();
            }
        }

        /// <summary>Animate only when both Blend's Smooth UI and Windows "Animation effects" are on.</summary>
        public static bool AnimationsEnabled => smoothUi && SystemAnimationsEnabled;

        static bool SystemAnimationsEnabled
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

        public static int ActiveCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < entries.Count; i++)
                    if (!entries[i].Removed) n++;
                return n;
            }
        }

        public static bool TimerRunning => timer != null && timer.Enabled;
        public static bool HighResTimerActive => highResActive;
        public static int HighResPeriodBalance => highResBalance;

        // ---------------------------------------------------------------- easing & interpolation
        public static float Clamp01(float t) => t <= 0f ? 0f : t >= 1f ? 1f : t;

        /// <summary>Quintic ease-out: 1 - (1 - t)^5 (immediate response in the first 30ms, long velvety tail).</summary>
        public static float EaseOutQuint(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            float inv2 = inv * inv;
            return 1f - inv2 * inv2 * inv;
        }

        /// <summary>Cubic ease-out: 1 - (1 - t)^3.</summary>
        public static float EaseOutCubic(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>Default ease-out (Quintic: 1 - (1 - t)^5).</summary>
        public static float EaseOut(float t) => EaseOutQuint(t);

        /// <summary>Quintic ease-in-out S-curve.</summary>
        public static float EaseInOutQuint(float t)
        {
            t = Clamp01(t);
            if (t < 0.5f) return 16f * t * t * t * t * t;
            float inv = -2f * t + 2f;
            float inv2 = inv * inv;
            return 1f - inv2 * inv2 * inv * 0.5f;
        }

        /// <summary>Smooth S-curve for elements that move across fixed duration.</summary>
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
            public bool IsSpring;
            public SpringFloat Spring;
            public float From, To, Current;
            public double StartMs, DurationMs;
            public Func<float, float> Ease;
            public Action<float> Apply;
            public Action OnDone;
            public bool Removed;
        }

        /// <summary>
        /// Animates a scalar value for (owner, key) from <paramref name="current"/> to <paramref name="target"/>
        /// using Quintic ease-out by default. Safe to call repeatedly from OnPaint: never resets if target matches.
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
                if (OffUiThread(ctrl, () => To(owner, key, current, target, durationMs, apply, ease, onDone, allowHidden))) return;
                if (!allowHidden && (!ctrl.IsHandleCreated || !ctrl.Visible))
                {
                    Cancel(owner, key);
                    apply(target);
                    onDone?.Invoke();
                    return;
                }
            }

            Entry existing = Find(owner, key);
            float startVal = existing != null ? (existing.IsSpring ? existing.Spring.Value : existing.Current) : current;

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
                if (!existing.IsSpring && Math.Abs(existing.To - target) < 0.0005f)
                {
                    existing.Apply = apply;
                    existing.OnDone = onDone;
                    EnsureTimerStarted();
                    return;
                }
                existing.IsSpring = false;
                existing.Spring = null;
                existing.From = startVal;
                existing.To = target;
                existing.Current = startVal;
                existing.StartMs = now;
                existing.DurationMs = durationMs;
                existing.Ease = ease ?? EaseOutQuint;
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
                    IsSpring = false,
                    From = startVal,
                    To = target,
                    Current = startVal,
                    StartMs = now,
                    DurationMs = durationMs,
                    Ease = ease ?? EaseOutQuint,
                    Apply = apply,
                    OnDone = onDone,
                });
            }

            EnsureTimerStarted();
        }

        /// <summary>
        /// Drives a value for (owner, key) toward <paramref name="target"/> using analytical spring physics.
        /// Safe to call from OnPaint or MouseMove: preserves live momentum when retargeted mid-flight and
        /// never resets if target already matches.
        /// </summary>
        public static void SpringTo(
            object owner,
            string key,
            float current,
            float target,
            Action<float> apply,
            float naturalFreq = 32f,
            float dampingRatio = 0.86f,
            float epsilon = 0.001f,
            Action onDone = null,
            bool allowHidden = false)
        {
            if (owner == null || apply == null) return;
            if (owner is Control ctrl)
            {
                if (ctrl.IsDisposed || ctrl.Disposing) { Cancel(owner); return; }
                if (OffUiThread(ctrl, () => SpringTo(owner, key, current, target, apply, naturalFreq, dampingRatio, epsilon, onDone, allowHidden))) return;
                if (!allowHidden && (!ctrl.IsHandleCreated || !ctrl.Visible))
                {
                    Cancel(owner, key);
                    apply(target);
                    onDone?.Invoke();
                    return;
                }
            }

            float eps = Math.Max(1e-5f, epsilon);
            Entry existing = Find(owner, key);
            float startVal = existing != null ? (existing.IsSpring ? existing.Spring.Value : existing.Current) : current;

            if (!AnimationsEnabled)
            {
                if (existing != null) RemoveEntry(existing);
                apply(target);
                onDone?.Invoke();
                StopIfIdle();
                return;
            }

            if (existing == null && Math.Abs(target - startVal) <= eps)
            {
                apply(target);
                onDone?.Invoke();
                StopIfIdle();
                return;
            }

            if (existing != null)
            {
                if (existing.IsSpring && existing.Spring != null)
                {
                    if (Math.Abs(existing.Spring.Target - target) <= eps * 0.5f)
                    {
                        existing.Apply = apply;
                        existing.OnDone = onDone;
                        EnsureTimerStarted();
                        return;
                    }
                    existing.Spring.NaturalFreq = Math.Max(1f, naturalFreq);
                    existing.Spring.DampingRatio = Math.Max(0.1f, dampingRatio);
                    existing.Spring.Epsilon = eps;
                    existing.Spring.SetTarget(target);
                }
                else
                {
                    var sp = new SpringFloat(startVal, naturalFreq, dampingRatio, eps);
                    sp.SetTarget(target);
                    existing.IsSpring = true;
                    existing.Spring = sp;
                }
                existing.To = target;
                existing.Current = startVal;
                existing.Apply = apply;
                existing.OnDone = onDone;
                existing.Removed = false;
            }
            else
            {
                var sp = new SpringFloat(startVal, naturalFreq, dampingRatio, eps);
                sp.SetTarget(target);
                entries.Add(new Entry
                {
                    Owner = owner,
                    Key = key ?? "",
                    IsSpring = true,
                    Spring = sp,
                    From = startVal,
                    To = target,
                    Current = startVal,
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

        /// <summary>Snaps every running tween and spring to its target, runs their completions, and stops the timer.</summary>
        public static void FlushAll()
        {
            var pending = entries.FindAll(e => !e.Removed);
            foreach (var e in pending) e.Removed = true;
            if (!ticking) entries.RemoveAll(e => e.Removed);
            foreach (var e in pending)
            {
                if (e.Owner is Control c && (c.IsDisposed || c.Disposing)) continue;
                var entry = e;
                Log.Safe(() => entry.Apply(entry.IsSpring && entry.Spring != null ? entry.Spring.Target : entry.To));
                if (entry.OnDone != null) Log.Safe(entry.OnDone);
            }
            StopIfIdle();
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

        static void AcquireHighResPeriod()
        {
            if (highResActive) return;
            highResActive = true;
            highResBalance++;
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    timeBeginPeriod(1);
            }
            catch { }
        }

        static void ReleaseHighResPeriod()
        {
            if (!highResActive) return;
            highResActive = false;
            highResBalance--;
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    timeEndPeriod(1);
            }
            catch { }
        }

        // A call from a background thread (an await that resumed off the UI thread) is passed to the control's
        // own thread. Run there, the shared timer's window would belong to a thread with no message loop:
        // it would never tick, and every animation in Blend would stay stuck at its first frame.
        static bool OffUiThread(Control ctrl, Action again)
        {
            if (!ctrl.IsHandleCreated || !ctrl.InvokeRequired) return false;
            try { ctrl.BeginInvoke(again); } catch { }
            return true;
        }

        static void EnsureTimerStarted()
        {
            if (ActiveCount == 0) return;
            AcquireHighResPeriod();
            if (timer == null)
            {
                timer = new Timer { Interval = 8 };   // ~120fps while active with timeBeginPeriod(1)
                timer.Tick += (o, e) => Log.Safe(Tick);
            }
            if (!timer.Enabled)
            {
                lastTickMs = clock.Elapsed.TotalMilliseconds;
                timer.Start();
            }
        }

        static void StopIfIdle()
        {
            if (ActiveCount > 0) return;
            if (entries.Count > 0 && !ticking) entries.Clear();
            if (timer != null && timer.Enabled) timer.Stop();
            ReleaseHighResPeriod();
        }

        static void Tick()
        {
            if (ActiveCount == 0) { StopIfIdle(); return; }
            double now = clock.Elapsed.TotalMilliseconds;
            double rawDt = (now - lastTickMs) / 1000.0;
            lastTickMs = now;
            float dt = rawDt <= 0.0 ? 0.008f : rawDt > 0.050 ? 0.050f : (float)rawDt;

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

                    if (e.IsSpring && e.Spring != null)
                    {
                        bool moving = e.Spring.Step(dt);
                        e.Current = e.Spring.Value;
                        if (!moving)
                        {
                            e.Removed = true;
                            e.Apply(e.Spring.Target);
                            if (e.OnDone != null)
                            {
                                if (completed == null) completed = new List<Action>();
                                completed.Add(e.OnDone);
                            }
                        }
                        else
                        {
                            e.Apply(e.Current);
                        }
                    }
                    else
                    {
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
