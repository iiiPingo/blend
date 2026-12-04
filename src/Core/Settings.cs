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
        public bool AutoRegister = true;                 // autoregister=0: Unregister was picked, so never register on its own
        public bool KeepOnTop;                           // keepontop=1: Pin is on
        public bool Mini;                                // mini=1: pinned as the small mini-player
        public Rectangle MiniWindow = Rectangle.Empty;   // miniwindow=x,y,w,h
        public bool Hold2x = true;                       // hold2x=0: holding the video or a side button does nothing
        public WatchMode Watch = WatchMode.Custom;       // watch=sub | dub | custom
        public string AudioLang = "", SubLang = "";      // audiolang (the dub language) / sublang: mpv language lists, empty = auto
        public readonly SubtitleStyle Subs = new SubtitleStyle();   // subfont, subsize, subpos, subcolor, suboutline, subshadow, subbox, forceass

        public const double MinHideDelay = 0.5, MaxHideDelay = 10, OldHideDelay = 1;
        public static readonly double DefaultHideDelay = Math.Round(OldHideDelay / 1.38, 3);   // 0.725s: the bars leave 1.38x sooner
        public const int MinScrollStep = 1, MaxScrollStep = 25, MinSkipSeconds = 10, MaxSkipSeconds = 240;
        public double HideDelay = DefaultHideDelay;      // barhide: seconds the bars stay after the mouse rests (only written when picked)
        public bool ShowSkip;                            // showskip=1: the Skip intro button on the bar (the shortcut is always there)
        public bool ShowAnime4K = true, ShowCompare = true, ShowBarsButton = true, ShowEdit = true, ShowQueue = true, ShowCopy = true, ShowSpeed = true;
        public bool ChapterTicks = true;                 // chapterticks=0: a plain seek bar
        public int ScrollStep = 5;                       // scrollstep: volume per wheel notch over the video
        public bool AutoSkipIntro, AutoSkipOutro;        // autoskipintro / autoskipoutro
        public bool AutoSyncSubs;                         // autosyncsubs: line subtitles up with the speech on open
        public bool ResumePlayback = true;               // resume=0: always start videos from the beginning
        public bool SmoothMotion;                        // smoothmotion=1: mpv display-resample interpolation
        public bool DialogueBoost;                       // dialogueboost=1: dynaudnorm audio filter
        public int SkipSeconds = 85;                     // introskip: how far to jump in a video without chapters
        public bool AutoPlayNext = true;                 // autoplaynext=0: stop after a video ends instead of advancing Up Next
        public bool SnapKeyframes = true;                // snapkeyframes=0: free trim without snapping to keyframes
        public bool ExportCopyFile;                      // exportcopy=1: copy finished export file to clipboard
        public string ExportFolder = "";                 // exportfolder: empty = next to source video
        public int ExportTargetMb = 25;                  // exportmb: last picked target file size in MB
        public int ExportResCap = 0;                     // exportcap: 0 | 1080 | 720 | 480
        public string ExportEncoder = "auto";            // exportenc: auto | nvenc | qsv | amf | x264
        public readonly ShortcutMap Shortcuts = new ShortcutMap();  // key.<action>=Shift+Left,J (only changed ones are written)

        public void Clamp()
        {
            HideDelay = double.IsNaN(HideDelay) ? DefaultHideDelay : Math.Max(MinHideDelay, Math.Min(MaxHideDelay, HideDelay));
            ScrollStep = Math.Max(MinScrollStep, Math.Min(MaxScrollStep, ScrollStep));
            SkipSeconds = Math.Max(MinSkipSeconds, Math.Min(MaxSkipSeconds, SkipSeconds));
            ExportTargetMb = Math.Max(1, Math.Min(4096, ExportTargetMb));
            if (ExportResCap != 0 && ExportResCap != 480 && ExportResCap != 720 && ExportResCap != 1080) ExportResCap = 0;
            Subs.Clamp();
        }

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
                    if (k.StartsWith("key.")) { s.Shortcuts.Load(k.Substring(4), v); continue; }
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
                        case "autoregister": s.AutoRegister = v != "0"; break;
                        case "watch": s.Watch = TrackPicker.ParseMode(v); break;
                        // the old key held 1s as the default for everyone: only a value picked by hand carries over
                        case "hidedelay": if (Number(v, out double old) && Math.Abs(old - OldHideDelay) > 1e-9) s.HideDelay = old; break;
                        case "barhide": if (Number(v, out double delay)) s.HideDelay = delay; break;
                        case "showskip": s.ShowSkip = v == "1"; break;
                        case "showanime4k": s.ShowAnime4K = v != "0"; break;
                        case "showcompare": s.ShowCompare = v != "0"; break;
                        case "showbars": s.ShowBarsButton = v != "0"; break;
                        case "showedit": s.ShowEdit = v != "0"; break;
                        case "showqueue": s.ShowQueue = v != "0"; break;
                        case "showcopy": s.ShowCopy = v != "0"; break;
                        case "showspeed": s.ShowSpeed = v != "0"; break;
                        case "chapterticks": s.ChapterTicks = v != "0"; break;
                        case "scrollstep": if (int.TryParse(v, out int step)) s.ScrollStep = step; break;
                        case "autoskipintro": s.AutoSkipIntro = v == "1"; break;
                        case "autoskipoutro": s.AutoSkipOutro = v == "1"; break;
                        case "autosyncsubs": s.AutoSyncSubs = v == "1"; break;
                        case "resume": s.ResumePlayback = v != "0"; break;
                        case "smoothmotion": s.SmoothMotion = v == "1"; break;
                        case "dialogueboost": s.DialogueBoost = v == "1"; break;
                        case "introskip": if (int.TryParse(v, out int secs)) s.SkipSeconds = secs; break;
                        case "autoplaynext": s.AutoPlayNext = v != "0"; break;
                        case "snapkeyframes": s.SnapKeyframes = v != "0"; break;
                        case "exportcopy": s.ExportCopyFile = v == "1"; break;
                        case "exportfolder": s.ExportFolder = v; break;
                        case "exportmb": if (int.TryParse(v, out int emb)) s.ExportTargetMb = emb; break;
                        case "exportcap": if (int.TryParse(v, out int cap)) s.ExportResCap = cap; break;
                        case "exportenc": s.ExportEncoder = v; break;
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
            s.Clamp();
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
        static string Flag(bool on) => on ? "1" : "0";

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
                    sb.AppendLine("autoregister=" + Flag(AutoRegister));
                    sb.AppendLine("keepontop=" + (KeepOnTop ? "1" : "0"));
                    sb.AppendLine("mini=" + (Mini ? "1" : "0"));
                    if (!MiniWindow.IsEmpty) sb.AppendLine("miniwindow=" + Rect(MiniWindow));
                    sb.AppendLine("hold2x=" + (Hold2x ? "1" : "0"));
                    if (Math.Abs(HideDelay - DefaultHideDelay) > 1e-9) sb.AppendLine("barhide=" + HideDelay.ToString("0.###", CultureInfo.InvariantCulture));
                    sb.AppendLine("showskip=" + Flag(ShowSkip));
                    sb.AppendLine("showanime4k=" + Flag(ShowAnime4K));
                    sb.AppendLine("showcompare=" + Flag(ShowCompare));
                    sb.AppendLine("showbars=" + Flag(ShowBarsButton));
                    sb.AppendLine("showedit=" + Flag(ShowEdit));
                    sb.AppendLine("showqueue=" + Flag(ShowQueue));
                    sb.AppendLine("showcopy=" + Flag(ShowCopy));
                    sb.AppendLine("showspeed=" + Flag(ShowSpeed));
                    sb.AppendLine("chapterticks=" + Flag(ChapterTicks));
                    sb.AppendLine("scrollstep=" + ScrollStep);
                    sb.AppendLine("autoskipintro=" + Flag(AutoSkipIntro));
                    sb.AppendLine("autoskipoutro=" + Flag(AutoSkipOutro));
                    sb.AppendLine("autosyncsubs=" + Flag(AutoSyncSubs));
                    sb.AppendLine("resume=" + Flag(ResumePlayback));
                    sb.AppendLine("smoothmotion=" + Flag(SmoothMotion));
                    sb.AppendLine("dialogueboost=" + Flag(DialogueBoost));
                    sb.AppendLine("introskip=" + SkipSeconds);
                    sb.AppendLine("autoplaynext=" + Flag(AutoPlayNext));
                    sb.AppendLine("snapkeyframes=" + Flag(SnapKeyframes));
                    sb.AppendLine("exportcopy=" + Flag(ExportCopyFile));
                    if (!string.IsNullOrWhiteSpace(ExportFolder)) sb.AppendLine("exportfolder=" + ExportFolder);
                    sb.AppendLine("exportmb=" + ExportTargetMb);
                    sb.AppendLine("exportcap=" + ExportResCap);
                    sb.AppendLine("exportenc=" + ExportEncoder);
                    sb.AppendLine("watch=" + TrackPicker.ModeName(Watch));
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
                    foreach (var a in ShortcutMap.Actions)
                        if (!Shortcuts.IsDefault(a.Id)) sb.AppendLine("key." + a.Id + "=" + Shortcuts.Stored(a.Id));
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
