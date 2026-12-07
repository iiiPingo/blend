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

    enum DialogueBoostLevel { Off, Light, Medium, Strong }

    enum AudioEqPreset { Flat, Dialogue, Night, Bass, Cinema, Custom }

    enum AudioOutputMode { Auto, Stereo, Mono }

    // Live audio processing engine using cleanly labelled libmpv audio filters:
    // @blendvoice (Dialogue boost), @blendnight (Night mode dynaudnorm), @blendeq (6-band EQ), @blendbal (L/R balance).
    // Filters are added/removed strictly by label so unrelated filters are never touched and 0% DSP runs when disabled.
    static class AudioFx
    {
        public const string VoiceLabel = "@blendvoice";
        public const string NightLabel = "@blendnight";
        public const string EqLabel = "@blendeq";
        public const string BalanceLabel = "@blendbal";
        public const string LegacyBoostLabel = "@blendboost";

        public const int BandCount = 6;
        public const double MinDb = -12.0, MaxDb = 12.0, DbStep = 0.5;
        public const int MinBalance = -100, MaxBalance = 100;
        public const double MinDelay = -5.0, MaxDelay = 5.0;

        public static readonly int[] BandHz = { 60, 230, 910, 3600, 7500, 14000 };
        public static readonly string[] BandLabels = { "60 Hz", "230 Hz", "910 Hz", "3.6 kHz", "7.5 kHz", "14 kHz" };

        public static readonly DialogueBoostLevel[] AllDialogue = { DialogueBoostLevel.Off, DialogueBoostLevel.Light, DialogueBoostLevel.Medium, DialogueBoostLevel.Strong };
        public static readonly AudioEqPreset[] AllPresets = { AudioEqPreset.Flat, AudioEqPreset.Dialogue, AudioEqPreset.Night, AudioEqPreset.Bass, AudioEqPreset.Cinema, AudioEqPreset.Custom };
        public static readonly AudioOutputMode[] AllOutputs = { AudioOutputMode.Auto, AudioOutputMode.Stereo, AudioOutputMode.Mono };

        public static string DialogueKey(DialogueBoostLevel l)
        {
            switch (l)
            {
                case DialogueBoostLevel.Light: return "light";
                case DialogueBoostLevel.Medium: return "medium";
                case DialogueBoostLevel.Strong: return "strong";
                default: return "off";
            }
        }

        public static string DialogueLabel(DialogueBoostLevel l)
        {
            switch (l)
            {
                case DialogueBoostLevel.Light: return "Light";
                case DialogueBoostLevel.Medium: return "Medium";
                case DialogueBoostLevel.Strong: return "Strong";
                default: return "Off";
            }
        }

        // Migrates legacy dialogueboost=1 -> Medium cleanly so existing users keep their preference.
        public static DialogueBoostLevel ParseDialogue(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            switch (s)
            {
                case "light": return DialogueBoostLevel.Light;
                case "1":
                case "true":
                case "on":
                case "medium": return DialogueBoostLevel.Medium;
                case "strong": return DialogueBoostLevel.Strong;
                default: return DialogueBoostLevel.Off;
            }
        }

        public static string PresetKey(AudioEqPreset p)
        {
            switch (p)
            {
                case AudioEqPreset.Dialogue: return "dialogue";
                case AudioEqPreset.Night: return "night";
                case AudioEqPreset.Bass: return "bass";
                case AudioEqPreset.Cinema: return "cinema";
                case AudioEqPreset.Custom: return "custom";
                default: return "flat";
            }
        }

        public static string PresetLabel(AudioEqPreset p)
        {
            switch (p)
            {
                case AudioEqPreset.Dialogue: return "Dialogue";
                case AudioEqPreset.Night: return "Night";
                case AudioEqPreset.Bass: return "Bass";
                case AudioEqPreset.Cinema: return "Cinema";
                case AudioEqPreset.Custom: return "Custom";
                default: return "Flat";
            }
        }

        public static AudioEqPreset ParsePreset(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            switch (s)
            {
                case "dialogue": return AudioEqPreset.Dialogue;
                case "night": return AudioEqPreset.Night;
                case "bass": return AudioEqPreset.Bass;
                case "cinema": return AudioEqPreset.Cinema;
                case "custom": return AudioEqPreset.Custom;
                default: return AudioEqPreset.Flat;
            }
        }

        public static double[] PresetBands(AudioEqPreset p)
        {
            switch (p)
            {
                case AudioEqPreset.Dialogue: return new[] { -2.0, -1.0, 2.5, 4.0, 2.0, 0.0 };
                case AudioEqPreset.Night: return new[] { -3.0, -1.0, 1.5, 2.5, 0.0, -2.0 };
                case AudioEqPreset.Bass: return new[] { 5.5, 3.0, 0.0, 0.0, 0.5, 1.0 };
                case AudioEqPreset.Cinema: return new[] { 3.5, 1.5, -1.0, 2.0, 2.5, 1.5 };
                default: return new[] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 };
            }
        }

        public static string OutputKey(AudioOutputMode m)
        {
            switch (m)
            {
                case AudioOutputMode.Stereo: return "stereo";
                case AudioOutputMode.Mono: return "mono";
                default: return "auto";
            }
        }

        public static string OutputLabel(AudioOutputMode m)
        {
            switch (m)
            {
                case AudioOutputMode.Stereo: return "Stereo";
                case AudioOutputMode.Mono: return "Mono";
                default: return "Auto";
            }
        }

        public static AudioOutputMode ParseOutput(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            switch (s)
            {
                case "stereo": return AudioOutputMode.Stereo;
                case "mono": return AudioOutputMode.Mono;
                default: return AudioOutputMode.Auto;
            }
        }

        public static string MpvChannels(AudioOutputMode m)
        {
            switch (m)
            {
                case AudioOutputMode.Stereo: return "stereo";
                case AudioOutputMode.Mono: return "mono";
                default: return "auto-safe";
            }
        }

        public static double ClampDb(double db)
        {
            if (double.IsNaN(db) || double.IsInfinity(db)) return 0.0;
            double stepped = Math.Round(db * 2.0, MidpointRounding.AwayFromZero) / 2.0;
            return Math.Max(MinDb, Math.Min(MaxDb, stepped));
        }

        public static int ClampBalance(int bal) => Math.Max(MinBalance, Math.Min(MaxBalance, bal));

        public static double ClampDelay(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec)) return 0.0;
            return Math.Max(MinDelay, Math.Min(MaxDelay, Math.Round(sec * 1000.0) / 1000.0));
        }

        public static string FormatDb(double db)
        {
            double c = ClampDb(db);
            if (Math.Abs(c) < 0.01) return "0 dB";
            return (c > 0 ? "+" : "") + c.ToString("0.#", CultureInfo.InvariantCulture) + " dB";
        }

        public static string FormatBalance(int bal)
        {
            int c = ClampBalance(bal);
            if (c == 0) return "Center";
            return c < 0
                ? "L " + (-c).ToString(CultureInfo.InvariantCulture) + "%"
                : "R " + c.ToString(CultureInfo.InvariantCulture) + "%";
        }

        public static string FormatDelay(double sec)
        {
            double c = ClampDelay(sec);
            int ms = (int)Math.Round(c * 1000.0);
            if (ms == 0) return "0 ms";
            return (ms > 0 ? "+" : "") + ms.ToString(CultureInfo.InvariantCulture) + " ms";
        }

        public static double[] EnsureBands(double[] bands)
        {
            var res = new double[BandCount];
            if (bands != null)
                for (int i = 0; i < BandCount && i < bands.Length; i++)
                    res[i] = ClampDb(bands[i]);
            return res;
        }

        public static double[] ParseBands(string raw)
        {
            var res = new double[BandCount];
            if (string.IsNullOrWhiteSpace(raw)) return res;
            var parts = raw.Split(',');
            for (int i = 0; i < BandCount && i < parts.Length; i++)
                if (double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    res[i] = ClampDb(d);
            return res;
        }

        public static string SerializeBands(double[] bands)
        {
            var b = EnsureBands(bands);
            var s = new string[BandCount];
            for (int i = 0; i < BandCount; i++)
                s[i] = b[i].ToString("0.#", CultureInfo.InvariantCulture);
            return string.Join(",", s);
        }

        public static bool IsEqFlat(double[] bands)
        {
            if (bands == null) return true;
            for (int i = 0; i < BandCount && i < bands.Length; i++)
                if (Math.Abs(ClampDb(bands[i])) >= 0.01) return false;
            return true;
        }

        public static void ApplyPreset(Settings st, AudioEqPreset preset)
        {
            if (st == null) return;
            st.EqPreset = preset;
            if (preset != AudioEqPreset.Custom)
                st.EqBands = PresetBands(preset);
            else
                st.EqBands = EnsureBands(st.EqBands);
        }

        public static void SetBand(Settings st, int index, double db)
        {
            if (st == null || index < 0 || index >= BandCount) return;
            st.EqBands = EnsureBands(st.EqBands);
            double clamped = ClampDb(db);
            if (Math.Abs(st.EqBands[index] - clamped) < 0.01) return;
            st.EqBands[index] = clamped;
            st.EqPreset = AudioEqPreset.Custom;
        }

        public static bool IsDefault(Settings st)
        {
            if (st == null) return true;
            return st.DialogueBoost == DialogueBoostLevel.Off
                && !st.NightMode
                && st.EqPreset == AudioEqPreset.Flat
                && IsEqFlat(st.EqBands)
                && st.AudioChannels == AudioOutputMode.Auto
                && ClampBalance(st.AudioBalance) == 0;
        }

        public static void Reset(Settings st)
        {
            if (st == null) return;
            st.DialogueBoost = DialogueBoostLevel.Off;
            st.NightMode = false;
            st.EqPreset = AudioEqPreset.Flat;
            st.EqBands = new double[BandCount];
            st.AudioChannels = AudioOutputMode.Auto;
            st.AudioBalance = 0;
        }

        public static string Signature(Settings st)
        {
            if (st == null) return "";
            return DialogueKey(st.DialogueBoost) + "|"
                + (st.NightMode ? "1" : "0") + "|"
                + PresetKey(st.EqPreset) + "|"
                + SerializeBands(st.EqBands) + "|"
                + OutputKey(st.AudioChannels) + "|"
                + ClampBalance(st.AudioBalance).ToString(CultureInfo.InvariantCulture);
        }

        // Pure filter spec builders (null when disabled -> 0% DSP overhead)
        public static string VoiceFilterSpec(DialogueBoostLevel level)
        {
            switch (level)
            {
                case DialogueBoostLevel.Light:
                    return VoiceLabel + ":lavfi=[highpass=f=85,equalizer=f=1200:t=q:w=1.1:g=1.5,equalizer=f=2800:t=q:w=1.2:g=2.5]";
                case DialogueBoostLevel.Medium:
                    return VoiceLabel + ":lavfi=[highpass=f=100,equalizer=f=260:t=q:w=1.0:g=-1.5,equalizer=f=1200:t=q:w=1.1:g=2.5,equalizer=f=2800:t=q:w=1.2:g=4,equalizer=f=5000:t=q:w=1.4:g=1.5]";
                case DialogueBoostLevel.Strong:
                    return VoiceLabel + ":lavfi=[highpass=f=110,equalizer=f=250:t=q:w=1.0:g=-2.5,equalizer=f=1200:t=q:w=1.1:g=3.5,equalizer=f=2800:t=q:w=1.2:g=5.5,equalizer=f=5000:t=q:w=1.4:g=2.5,alimiter=limit=0.95:attack=5:release=50]";
                default:
                    return null;
            }
        }

        public static string NightFilterSpec(bool on) =>
            on ? NightLabel + ":dynaudnorm=f=200:g=15:p=0.90:m=10:s=5" : null;

        public static string EqFilterSpec(double[] bands)
        {
            if (IsEqFlat(bands)) return null;
            var parts = new System.Collections.Generic.List<string>(BandCount);
            for (int i = 0; i < BandCount && i < bands.Length; i++)
            {
                double g = ClampDb(bands[i]);
                if (Math.Abs(g) < 0.01) continue;
                parts.Add("equalizer=f=" + BandHz[i].ToString(CultureInfo.InvariantCulture) + ":t=q:w=1.4:g=" + g.ToString("0.#", CultureInfo.InvariantCulture));
            }
            return parts.Count == 0 ? null : EqLabel + ":lavfi=[" + string.Join(",", parts) + "]";
        }

        public static string BalanceFilterSpec(int balance)
        {
            int b = ClampBalance(balance);
            if (b == 0) return null;
            double left = b > 0 ? (100 - b) / 100.0 : 1.0;
            double right = b < 0 ? (100 + b) / 100.0 : 1.0;
            return BalanceLabel + ":lavfi=[pan=stereo|c0=" + left.ToString("0.##", CultureInfo.InvariantCulture) + "*c0|c1=" + right.ToString("0.##", CultureInfo.InvariantCulture) + "*c1]";
        }

        public static void ApplyFilter(IPlayer player, string label, string spec)
        {
            if (player == null) return;
            Log.Safe(() =>
            {
                if (!string.IsNullOrEmpty(spec)) player.Command("af", "add", spec);
                else player.Command("af", "remove", label);
            });
        }

        public static void Apply(IPlayer player, Settings st)
        {
            if (player == null || st == null) return;
            Log.Safe(() =>
            {
                ApplyFilter(player, VoiceLabel, VoiceFilterSpec(st.DialogueBoost));
                ApplyFilter(player, NightLabel, NightFilterSpec(st.NightMode));
                ApplyFilter(player, EqLabel, EqFilterSpec(st.EqBands));
                ApplyFilter(player, BalanceLabel, BalanceFilterSpec(st.AudioBalance));
                player.Set("audio-channels", MpvChannels(st.AudioChannels));
            });
        }

        public static double NudgeDelay(IPlayer player, double deltaSec)
        {
            if (player == null) return 0.0;
            double cur = Subtitles.Delay(player, "audio-delay");
            double next = ClampDelay(cur + deltaSec);
            Log.Safe(() => player.Set("audio-delay", next.ToString("0.###", CultureInfo.InvariantCulture)));
            return next;
        }

        public static void ResetDelay(IPlayer player)
        {
            if (player == null) return;
            Log.Safe(() => player.Set("audio-delay", "0"));
        }
    }

    static class DialogueBoost
    {
        public const string FilterLabel = AudioFx.VoiceLabel;

        public static void Apply(IPlayer player, DialogueBoostLevel level) =>
            AudioFx.ApplyFilter(player, AudioFx.VoiceLabel, AudioFx.VoiceFilterSpec(level));

        public static void Apply(IPlayer player, bool on) =>
            Apply(player, on ? DialogueBoostLevel.Medium : DialogueBoostLevel.Off);
    }
}
