using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Blend
{
    // %APPDATA%\Blend\settings.ini: plain key=value lines, readable and hand-editable
    sealed class Settings
    {
        public string Theme = "dark";                    // theme=dark | oled
        public string Accent = "";                       // empty = Blend's default
        public Rectangle Window = Rectangle.Empty;       // window=x,y,w,h (negative w/h = maximized)
        public int Volume = 100;                         // volume=0..150
        public bool Muted;                               // muted=1
        public Anime4KMode Anime4K = Anime4KMode.Off;    // anime4k=off|fast|balanced|hq
        public bool BlackBars;                           // blackbars=1: remove letterbox / pillarbox on every file
        public bool RegisteredPlayer;                    // registered=1: shows up in Open with / Default apps
        public bool KeepOnTop;                           // keepontop=1: Pin is on
        public bool Mini;                                // mini=1: pinned as the small mini-player
        public Rectangle MiniWindow = Rectangle.Empty;   // miniwindow=x,y,w,h
        public bool Hold2x = true;                       // hold2x=0: holding the video or a side button does nothing
        public string AudioLang = "", SubLang = "";      // audiolang / sublang: mpv language lists, empty = auto
        public readonly SubtitleStyle Subs = new SubtitleStyle();   // subfont, subsize, subpos, subcolor, suboutline, subshadow, subbox, forceass

        // a file we couldn't read stays untouched: never overwrite his settings with defaults
        public bool SaveBlocked { get; private set; }

        public static Settings Load() => Load(Paths.Settings);

        public static Settings Load(string path)
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(path)) return s;
                string[] lines;
                try { lines = File.ReadAllLines(path, Encoding.UTF8); }
                catch (Exception ex) { s.SaveBlocked = true; Log.Crash(ex); return s; }
                foreach (var raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "theme": s.Theme = v.Equals("oled", StringComparison.OrdinalIgnoreCase) ? "oled" : "dark"; break;
                        case "accent": s.Accent = v; break;
                        case "window": s.Window = Rect(v); break;
                        case "miniwindow": s.MiniWindow = Rect(v); break;
                        case "volume": if (int.TryParse(v, out int vol)) s.Volume = Math.Max(0, Math.Min(150, vol)); break;
                        case "muted": s.Muted = v == "1"; break;
                        case "anime4k": s.Anime4K = Blend.Anime4K.Parse(v); break;
                        case "blackbars": s.BlackBars = v == "1"; break;
                        case "registered": s.RegisteredPlayer = v == "1"; break;
                        case "keepontop": s.KeepOnTop = v == "1"; break;
                        case "mini": s.Mini = v == "1"; break;
                        case "hold2x": s.Hold2x = v != "0"; break;
                        case "audiolang": s.AudioLang = v; break;
                        case "sublang": s.SubLang = v; break;
                        case "subfont": s.Subs.Font = v; break;
                        case "subsize": if (int.TryParse(v, out int size)) s.Subs.Size = size; break;
                        case "subpos": if (int.TryParse(v, out int pos)) s.Subs.Position = pos; break;
                        case "subcolor": s.Subs.Color = v; break;
                        case "suboutline": if (Number(v, out double outline)) s.Subs.Outline = outline; break;
                        case "subshadow": if (Number(v, out double shadow)) s.Subs.Shadow = shadow; break;
                        case "subbox": s.Subs.Box = v == "1"; break;
                        case "forceass": s.Subs.ForceAss = v == "1"; break;
                    }
                }
            }
            catch (Exception ex) { s.SaveBlocked = true; Log.Crash(ex); }
            s.Subs.Clamp();
            return s;
        }

        static Rectangle Rect(string v)
        {
            var p = v.Split(',').Select(x => int.TryParse(x.Trim(), out int n) ? n : int.MinValue).ToArray();
            return p.Length == 4 && p.All(n => n != int.MinValue) ? new Rectangle(p[0], p[1], p[2], p[3]) : Rectangle.Empty;
        }

        static bool Number(string v, out double d) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        static string Number(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
        static string Rect(Rectangle r) => r.X + "," + r.Y + "," + r.Width + "," + r.Height;

        static readonly object saveGate = new object();

        public void Save() => Save(Paths.Settings);

        public void Save(string path)
        {
            if (SaveBlocked) return;
            lock (saveGate)
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var sb = new StringBuilder();
                    sb.AppendLine("# Blend settings (safe to edit while Blend is closed)");
                    sb.AppendLine("theme=" + Theme);
                    sb.AppendLine("accent=" + Accent);
                    if (!Window.IsEmpty) sb.AppendLine("window=" + Rect(Window));
                    sb.AppendLine("volume=" + Math.Max(0, Math.Min(150, Volume)));
                    sb.AppendLine("muted=" + (Muted ? "1" : "0"));
                    sb.AppendLine("anime4k=" + Blend.Anime4K.Name(Anime4K));
                    sb.AppendLine("blackbars=" + (BlackBars ? "1" : "0"));
                    sb.AppendLine("registered=" + (RegisteredPlayer ? "1" : "0"));
                    sb.AppendLine("keepontop=" + (KeepOnTop ? "1" : "0"));
                    sb.AppendLine("mini=" + (Mini ? "1" : "0"));
                    if (!MiniWindow.IsEmpty) sb.AppendLine("miniwindow=" + Rect(MiniWindow));
                    sb.AppendLine("hold2x=" + (Hold2x ? "1" : "0"));
                    sb.AppendLine("audiolang=" + AudioLang);
                    sb.AppendLine("sublang=" + SubLang);
                    sb.AppendLine("subfont=" + Subs.Font);
                    sb.AppendLine("subsize=" + Subs.Size);
                    sb.AppendLine("subpos=" + Subs.Position);
                    sb.AppendLine("subcolor=" + Subs.Color);
                    sb.AppendLine("suboutline=" + Number(Subs.Outline));
                    sb.AppendLine("subshadow=" + Number(Subs.Shadow));
                    sb.AppendLine("subbox=" + (Subs.Box ? "1" : "0"));
                    sb.AppendLine("forceass=" + (Subs.ForceAss ? "1" : "0"));
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
