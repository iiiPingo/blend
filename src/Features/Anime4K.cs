using System;
using System.IO;
using System.Linq;

namespace Blend
{
    enum Anime4KMode { Off, Fast, Balanced, HQ }

    // Anime4K v4 shader chains (the official mpv "Mode A" recipes) and switching them live.
    static class Anime4K
    {
        public static readonly Anime4KMode[] All = { Anime4KMode.Off, Anime4KMode.Fast, Anime4KMode.Balanced, Anime4KMode.HQ };

        public static string Name(Anime4KMode m) => m == Anime4KMode.Fast ? "fast" : m == Anime4KMode.Balanced ? "balanced" : m == Anime4KMode.HQ ? "hq" : "off";
        public static string Label(Anime4KMode m) => m == Anime4KMode.Fast ? "Fast" : m == Anime4KMode.Balanced ? "Balanced" : m == Anime4KMode.HQ ? "HQ" : "Off";

        public static Anime4KMode Parse(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "fast": return Anime4KMode.Fast;
                case "balanced": return Anime4KMode.Balanced;
                case "hq": return Anime4KMode.HQ;
                default: return Anime4KMode.Off;
            }
        }

        // shader file names, in order
        public static string[] Files(Anime4KMode m)
        {
            switch (m)
            {
                case Anime4KMode.Fast: return Chain("M", "M", "S");
                case Anime4KMode.Balanced: return Chain("L", "L", "M");
                case Anime4KMode.HQ: return Chain("VL", "VL", "M");
                default: return new string[0];
            }
        }

        static string[] Chain(string restore, string upscale, string second) => new[]
        {
            "Anime4K_Clamp_Highlights.glsl",
            "Anime4K_Restore_CNN_" + restore + ".glsl",
            "Anime4K_Upscale_CNN_x2_" + upscale + ".glsl",
            "Anime4K_AutoDownscalePre_x2.glsl",
            "Anime4K_AutoDownscalePre_x4.glsl",
            "Anime4K_Upscale_CNN_x2_" + second + ".glsl",
        };

        // every file any mode needs (setup checks these)
        public static string[] Required => All.SelectMany(Files).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        public static bool Ready(string dir) => Required.All(f => File.Exists(Path.Combine(dir, f)));

        // the value for mpv's glsl-shaders list (";" separates entries on Windows); "" = no shaders
        public static string ShaderList(Anime4KMode m, string dir) => string.Join(";", Files(m).Select(f => Path.Combine(dir, f)));
    }

    // Applies the picked mode and handles Hold to compare (original while held, upscaled again on release).
    sealed class Anime4KController
    {
        readonly IPlayer player;
        readonly string dir;
        public Anime4KMode Mode { get; private set; }
        public Anime4KMode LastPreset { get; private set; } = Anime4KMode.Balanced;
        public bool Comparing { get; private set; }
        public event Action Changed;

        public Anime4KController(IPlayer player, string shaderDir, Anime4KMode start)
        {
            this.player = player;
            dir = shaderDir;
            Mode = start;
            if (start != Anime4KMode.Off) LastPreset = start;
        }

        public bool Active => Mode != Anime4KMode.Off && !Comparing;

        public void Apply() => player.Set("glsl-shaders", Active ? Anime4K.ShaderList(Mode, dir) : "");

        public void SetMode(Anime4KMode m)
        {
            Mode = m;
            if (m != Anime4KMode.Off) LastPreset = m;
            Comparing = false;
            Apply();
            Changed?.Invoke();
        }

        public Anime4KMode Toggle()
        {
            var next = Mode == Anime4KMode.Off ? LastPreset : Anime4KMode.Off;
            SetMode(next);
            return next;
        }

        public void BeginCompare()
        {
            if (Comparing || Mode == Anime4KMode.Off) return;
            Comparing = true;
            Apply();
            Changed?.Invoke();
        }

        public void EndCompare()
        {
            if (!Comparing) return;
            Comparing = false;
            Apply();
            Changed?.Invoke();
        }
    }
}
