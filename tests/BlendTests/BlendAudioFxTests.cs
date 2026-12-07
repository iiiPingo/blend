using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void BlendAudioFx_()
        {
            // 1. Legacy dialogueboost=1 migration -> Medium, dialogueboost=0 -> Off
            string legacyPath = Path.Combine(sandbox, "audio-legacy.ini");
            File.WriteAllText(legacyPath, "dialogueboost=1\n");
            var migrated = Settings.Load(legacyPath);
            Eq(DialogueBoostLevel.Medium, migrated.DialogueBoost, "legacy dialogueboost=1 migrates to Medium");

            File.WriteAllText(legacyPath, "dialogueboost=0\n");
            Eq(DialogueBoostLevel.Off, Settings.Load(legacyPath).DialogueBoost, "legacy dialogueboost=0 migrates to Off");

            File.WriteAllText(legacyPath, "dialogueboost=strong\n");
            Eq(DialogueBoostLevel.Strong, Settings.Load(legacyPath).DialogueBoost, "dialogueboost=strong parses cleanly");

            // 2. Defaults: everything off/flat/auto/center with 0% DSP overhead
            var def = new Settings();
            Ok(AudioFx.IsDefault(def), "default audio settings report IsDefault=true");
            Eq(DialogueBoostLevel.Off, def.DialogueBoost, "default DialogueBoost is Off");
            Ok(!def.NightMode, "default NightMode is Off");
            Eq(AudioEqPreset.Flat, def.EqPreset, "default EqPreset is Flat");
            Ok(AudioFx.IsEqFlat(def.EqBands), "default EQ bands are all 0 dB");
            Eq(AudioOutputMode.Auto, def.AudioChannels, "default AudioChannels is Auto");
            Eq(0, def.AudioBalance, "default AudioBalance is 0");

            // Pure filter string generation when disabled -> null (0 filters)
            Ok(AudioFx.VoiceFilterSpec(DialogueBoostLevel.Off) == null, "VoiceFilterSpec(Off) is null");
            Ok(AudioFx.NightFilterSpec(false) == null, "NightFilterSpec(false) is null");
            Ok(AudioFx.EqFilterSpec(def.EqBands) == null, "EqFilterSpec(Flat) is null (0% overhead)");
            Ok(AudioFx.BalanceFilterSpec(0) == null, "BalanceFilterSpec(0) is null (0% overhead)");

            // 3. Pure filter specs when enabled (exact labels, no harshness, clean clamping)
            string light = AudioFx.VoiceFilterSpec(DialogueBoostLevel.Light);
            string medium = AudioFx.VoiceFilterSpec(DialogueBoostLevel.Medium);
            string strong = AudioFx.VoiceFilterSpec(DialogueBoostLevel.Strong);
            Ok(light != null && light.StartsWith("@blendvoice:lavfi=["), "Light voice filter uses @blendvoice label");
            Ok(medium != null && medium.StartsWith("@blendvoice:lavfi=[") && medium != light, "Medium voice filter differs from Light");
            Ok(strong != null && strong.StartsWith("@blendvoice:lavfi=[") && strong.Contains("alimiter"), "Strong voice filter includes limiter");

            string night = AudioFx.NightFilterSpec(true);
            Ok(night != null && night.StartsWith("@blendnight:dynaudnorm="), "Night mode uses @blendnight dynaudnorm filter");

            // EQ presets & custom band transitions
            var eqSt = new Settings();
            AudioFx.ApplyPreset(eqSt, AudioEqPreset.Bass);
            Eq(AudioEqPreset.Bass, eqSt.EqPreset, "applying Bass preset sets EqPreset");
            Ok(eqSt.EqBands[0] > 0 && !AudioFx.IsEqFlat(eqSt.EqBands), "Bass preset boosts 60 Hz band");
            string bassSpec = AudioFx.EqFilterSpec(eqSt.EqBands);
            Ok(bassSpec != null && bassSpec.StartsWith("@blendeq:lavfi=[") && bassSpec.Contains("f=60:") && !bassSpec.Contains("f=910:"),
                "EqFilterSpec emits @blendeq and skips 0 dB bands");

            // Dragging any band switches preset to Custom
            AudioFx.SetBand(eqSt, 3, 4.5);
            Eq(AudioEqPreset.Custom, eqSt.EqPreset, "dragging any EQ band switches preset to Custom");
            Eq(4.5, eqSt.EqBands[3], "custom band value stored in 0.5 dB step");

            // Band clamping
            AudioFx.SetBand(eqSt, 0, 99.0);
            Eq(12.0, eqSt.EqBands[0], "EQ band clamps to +12 dB");
            AudioFx.SetBand(eqSt, 1, -99.0);
            Eq(-12.0, eqSt.EqBands[1], "EQ band clamps to -12 dB");

            // Applying Flat preset zeros all 6 bands
            AudioFx.ApplyPreset(eqSt, AudioEqPreset.Flat);
            Eq(AudioEqPreset.Flat, eqSt.EqPreset, "Flat preset restores Flat");
            Ok(AudioFx.IsEqFlat(eqSt.EqBands) && AudioFx.EqFilterSpec(eqSt.EqBands) == null, "Flat preset zeroes all bands and removes @blendeq");

            // Balance filter & clamping
            string balLeft = AudioFx.BalanceFilterSpec(-50);
            string balRight = AudioFx.BalanceFilterSpec(50);
            string balExtreme = AudioFx.BalanceFilterSpec(250);
            Ok(balLeft == "@blendbal:lavfi=[pan=stereo|c0=1*c0|c1=0.5*c1]", "left balance -50 attenuates right channel");
            Ok(balRight == "@blendbal:lavfi=[pan=stereo|c0=0.5*c0|c1=1*c1]", "right balance +50 attenuates left channel");
            Ok(balExtreme == "@blendbal:lavfi=[pan=stereo|c0=0*c0|c1=1*c1]", "balance > 100 clamps to +100");
            Eq("Center", AudioFx.FormatBalance(0), "balance 0 formats as Center");
            Eq("L 40%", AudioFx.FormatBalance(-40), "negative balance formats as L %");
            Eq("R 75%", AudioFx.FormatBalance(75), "positive balance formats as R %");

            // 4. Settings round-trip for all new audio settings
            string ini = Path.Combine(sandbox, "audio-rt.ini");
            var a = new Settings
            {
                DialogueBoost = DialogueBoostLevel.Strong,
                NightMode = true,
                EqPreset = AudioEqPreset.Custom,
                EqBands = new[] { 3.5, -2.0, 1.5, 4.0, -0.5, 2.0 },
                AudioChannels = AudioOutputMode.Stereo,
                AudioBalance = -35,
            };
            a.Save(ini);
            var b = Settings.Load(ini);
            Eq(DialogueBoostLevel.Strong, b.DialogueBoost, "DialogueBoost round-trip");
            Ok(b.NightMode, "NightMode round-trip");
            Eq(AudioEqPreset.Custom, b.EqPreset, "EqPreset Custom round-trip");
            Eq("3.5,-2,1.5,4,-0.5,2", AudioFx.SerializeBands(b.EqBands), "EqBands 6-band round-trip");
            Eq(AudioOutputMode.Stereo, b.AudioChannels, "AudioChannels round-trip");
            Eq(-35, b.AudioBalance, "AudioBalance round-trip");

            // Reset restores all defaults
            AudioFx.Reset(b);
            Ok(AudioFx.IsDefault(b), "AudioFx.Reset restores all defaults");

            // 5. Player filter apply & removal strictly by label + audio-channels
            var p = new FakePlayer();
            AudioFx.Apply(p, a);
            Ok(p.Log.Any(x => x.StartsWith("af add @blendvoice:")), "Apply adds @blendvoice");
            Ok(p.Log.Any(x => x.StartsWith("af add @blendnight:")), "Apply adds @blendnight");
            Ok(p.Log.Any(x => x.StartsWith("af add @blendeq:")), "Apply adds @blendeq");
            Ok(p.Log.Any(x => x.StartsWith("af add @blendbal:")), "Apply adds @blendbal");
            Eq("stereo", p.Get("audio-channels"), "Stereo output sets audio-channels=stereo");

            p.Log.Clear();
            AudioFx.Apply(p, def);
            Ok(p.Log.Contains("af remove @blendvoice"), "Apply(default) removes @blendvoice by label");
            Ok(p.Log.Contains("af remove @blendnight"), "Apply(default) removes @blendnight by label");
            Ok(p.Log.Contains("af remove @blendeq"), "Apply(default) removes @blendeq by label");
            Ok(p.Log.Contains("af remove @blendbal"), "Apply(default) removes @blendbal by label");
            Eq("auto-safe", p.Get("audio-channels"), "Auto output sets audio-channels=auto-safe");

            // Mono output
            def.AudioChannels = AudioOutputMode.Mono;
            AudioFx.Apply(p, def);
            Eq("mono", p.Get("audio-channels"), "Mono output sets audio-channels=mono");
            def.AudioChannels = AudioOutputMode.Auto;

            // 6. Audio sync delay nudging, clamping to [-5s, +5s], and reset
            AudioFx.ResetDelay(p);
            Eq("0", p.Get("audio-delay"), "ResetDelay sets audio-delay=0");
            Eq(0.05, AudioFx.NudgeDelay(p, 0.05), "NudgeDelay +50ms");
            Eq("+50 ms", AudioFx.FormatDelay(0.05), "FormatDelay +50 ms");
            Eq(0.3, AudioFx.NudgeDelay(p, 0.25), "NudgeDelay +250ms stacks to +300ms");
            Eq(5.0, AudioFx.NudgeDelay(p, 9.0), "NudgeDelay clamps at +5.0s");
            Eq(-5.0, AudioFx.NudgeDelay(p, -20.0), "NudgeDelay clamps at -5.0s");
            AudioFx.ResetDelay(p);
            Eq("0 ms", AudioFx.FormatDelay(Subtitles.Delay(p, "audio-delay")), "ResetDelay returns to 0 ms");

            // 7. Settings UI controls & smart search indexing
            var stUi = new Settings();
            using (var sf = new SettingsForm(1f, stUi, () => false, _ => { }, () => { }))
            {
                sf.Page = "video";
                var h = sf.Hits;
                Ok(h.ContainsKey("dialogueboost:off") && h.ContainsKey("dialogueboost:light") && h.ContainsKey("dialogueboost:medium") && h.ContainsKey("dialogueboost:strong"),
                    "Settings Video & Audio has Dialogue boost segmented controls");
                Ok(h.ContainsKey("nightmode"), "Settings Video & Audio has Night mode toggle");
                Ok(h.ContainsKey("eqpreset:flat") && h.ContainsKey("eqpreset:cinema") && h.ContainsKey("eqpreset:custom"),
                    "Settings Video & Audio has Equalizer preset pills");
                for (int i = 0; i < AudioFx.BandCount; i++)
                    Ok(h.ContainsKey("eq:" + i), "Settings Video & Audio has EQ slider eq:" + i);
                Ok(h.ContainsKey("audiochannels:auto") && h.ContainsKey("audiochannels:stereo") && h.ContainsKey("audiochannels:mono"),
                    "Settings Video & Audio has Channels segmented selector");
                Ok(h.ContainsKey("audiobalance") && h.ContainsKey("audioreset"),
                    "Settings Video & Audio has Balance slider and Reset audio button");

                // Clicking preset pill updates bands; dragging band switches to Custom; Reset audio restores default
                sf.Press("eqpreset:cinema");
                Eq(AudioEqPreset.Cinema, stUi.EqPreset, "clicking Cinema preset pill updates setting");
                sf.SetValue("eq:0", -4.0);
                Eq(AudioEqPreset.Custom, stUi.EqPreset, "adjusting EQ slider switches preset to Custom");
                sf.Press("audioreset");
                Ok(AudioFx.IsDefault(stUi), "Reset audio button restores all audio defaults");

                // Smart search finds new audio controls
                sf.SearchQuery = "night";
                Ok(sf.Hits.ContainsKey("nightmode"), "search 'night' finds Night mode");
                sf.SearchQuery = "equalizer";
                Ok(sf.Hits.ContainsKey("eqpreset:flat"), "search 'equalizer' finds Equalizer");
                sf.SearchQuery = "balance";
                Ok(sf.Hits.ContainsKey("audiobalance"), "search 'balance' finds Balance");
                sf.SearchQuery = "stereo";
                Ok(sf.Hits.ContainsKey("audiochannels:stereo"), "search 'stereo' finds Channels");
                sf.ClearSearch();
            }
        }
    }
}
