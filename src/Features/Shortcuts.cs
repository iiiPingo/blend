using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    enum ShortcutCategory
    {
        Playback,
        Navigation,
        VideoAudio,
        Subtitles,
        WindowTools,
        Editor,
    }

    sealed class ShortcutAction
    {
        public readonly string Id, Label;
        public readonly ShortcutCategory Category;
        public readonly Keys[] Defaults;
        public string Keywords;
        public bool Editor => Category == ShortcutCategory.Editor;

        public ShortcutAction(string id, string label, ShortcutCategory category, params Keys[] defaults)
        {
            Id = id;
            Label = label;
            Category = category;
            Defaults = defaults ?? new Keys[0];
        }

        public ShortcutAction WithKeywords(string keywords) { Keywords = keywords; return this; }
    }

    // Blend's central in-window shortcut registry: every user-facing action lives here with its category,
    // label, default key(s) (or empty / Keys.None for Unassigned), and search keywords.
    // Settings > Shortcuts renders and indexes directly from this list with zero extra boilerplate.
    // Esc is not in the list: it always leaves fullscreen, and cancels while a new key is being picked.
    sealed class ShortcutMap
    {
        public static readonly ShortcutCategory[] Categories =
        {
            ShortcutCategory.Playback,
            ShortcutCategory.Navigation,
            ShortcutCategory.VideoAudio,
            ShortcutCategory.Subtitles,
            ShortcutCategory.WindowTools,
            ShortcutCategory.Editor,
        };

        public static string CategoryLabel(ShortcutCategory cat)
        {
            switch (cat)
            {
                case ShortcutCategory.Playback: return "Playback";
                case ShortcutCategory.Navigation: return "Navigation";
                case ShortcutCategory.VideoAudio: return "Video & Audio";
                case ShortcutCategory.Subtitles: return "Subtitles";
                case ShortcutCategory.WindowTools: return "Window & Tools";
                case ShortcutCategory.Editor: return "Editor";
                default: return cat.ToString();
            }
        }

        public static readonly ShortcutAction[] Actions =
        {
            // Playback
            new ShortcutAction("play", "Play or pause", ShortcutCategory.Playback, Keys.Space),
            new ShortcutAction("speedup", "Speed +0.05x (wraps at 5x)", ShortcutCategory.Playback, Keys.D),
            new ShortcutAction("speeddown", "Speed -0.05x", ShortcutCategory.Playback, Keys.Shift | Keys.D),
            new ShortcutAction("speedreset", "Reset speed (1x)", ShortcutCategory.Playback, Keys.Control | Keys.D),
            new ShortcutAction("speedmenu", "Speed menu", ShortcutCategory.Playback).WithKeywords("playback rate menu"),
            new ShortcutAction("shuffle", "Shuffle queue", ShortcutCategory.Playback, Keys.Shift | Keys.S),
            new ShortcutAction("repeat", "Repeat mode", ShortcutCategory.Playback, Keys.R),
            new ShortcutAction("stopafter", "Stop after this episode", ShortcutCategory.Playback).WithKeywords("pause end episode"),

            // Navigation
            new ShortcutAction("skipintro", "Skip intro", ShortcutCategory.Navigation, Keys.S).WithKeywords("outro opening ending"),
            new ShortcutAction("back", "Back 5 seconds", ShortcutCategory.Navigation, Keys.Left),
            new ShortcutAction("forward", "Forward 5 seconds", ShortcutCategory.Navigation, Keys.Right),
            new ShortcutAction("back30", "Back 30 seconds", ShortcutCategory.Navigation, Keys.Shift | Keys.Left, Keys.J),
            new ShortcutAction("forward30", "Forward 30 seconds", ShortcutCategory.Navigation, Keys.Shift | Keys.Right),
            new ShortcutAction("nextchapter", "Next chapter", ShortcutCategory.Navigation, Keys.PageDown, Keys.Tab),
            new ShortcutAction("prevchapter", "Previous chapter", ShortcutCategory.Navigation, Keys.PageUp, Keys.Shift | Keys.Tab),
            new ShortcutAction("framenext", "Next frame", ShortcutCategory.Navigation, Keys.OemPeriod),
            new ShortcutAction("frameprev", "Previous frame", ShortcutCategory.Navigation, Keys.Oemcomma),
            new ShortcutAction("nextvideo", "Next video / episode", ShortcutCategory.Navigation).WithKeywords("next season queue mouse side button"),
            new ShortcutAction("prevvideo", "Previous video / episode", ShortcutCategory.Navigation).WithKeywords("previous season queue mouse side button"),
            new ShortcutAction("queue", "Up next queue", ShortcutCategory.Navigation, Keys.Q).WithKeywords("playlist episodes"),

            // Video & Audio
            new ShortcutAction("volup", "Volume up", ShortcutCategory.VideoAudio, Keys.Up),
            new ShortcutAction("voldown", "Volume down", ShortcutCategory.VideoAudio, Keys.Down),
            new ShortcutAction("mute", "Mute", ShortcutCategory.VideoAudio),
            new ShortcutAction("audiomenu", "Audio track menu", ShortcutCategory.VideoAudio).WithKeywords("sound language track"),
            new ShortcutAction("dialogueboost", "Dialogue boost", ShortcutCategory.VideoAudio).WithKeywords("voice audio loud quiet"),
            new ShortcutAction("anime4k", "Cycle Anime4K", ShortcutCategory.VideoAudio).WithKeywords("upscale shader quality"),
            new ShortcutAction("anime4kmenu", "Anime4K menu", ShortcutCategory.VideoAudio).WithKeywords("upscale shader"),
            new ShortcutAction("smoothmotion", "Smooth motion", ShortcutCategory.VideoAudio).WithKeywords("interpolation frame rate"),
            new ShortcutAction("blackbars", "Remove black bars", ShortcutCategory.VideoAudio).WithKeywords("crop ultrawide aspect"),
            new ShortcutAction("rotate", "Rotate 90\u00B0", ShortcutCategory.VideoAudio).WithKeywords("orientation turn"),
            new ShortcutAction("zoomin", "Zoom in", ShortcutCategory.VideoAudio, Keys.Control | Keys.Oemplus, Keys.Add),
            new ShortcutAction("zoomout", "Zoom out", ShortcutCategory.VideoAudio, Keys.Control | Keys.OemMinus, Keys.Subtract),
            new ShortcutAction("zoomreset", "Reset zoom", ShortcutCategory.VideoAudio, Keys.Control | Keys.D0, Keys.NumPad0),
            new ShortcutAction("copy", "Copy frame", ShortcutCategory.VideoAudio, Keys.Control | Keys.C).WithKeywords("screenshot clipboard"),
            new ShortcutAction("copysubs", "Copy frame with subtitles", ShortcutCategory.VideoAudio).WithKeywords("screenshot clipboard"),

            // Subtitles
            new ShortcutAction("submenu", "Subtitle settings menu", ShortcutCategory.Subtitles, Keys.L).WithKeywords("cc subtitles caption track style"),
            new ShortcutAction("subsecondary", "Secondary subtitle menu", ShortcutCategory.Subtitles).WithKeywords("cc dual subtitle top"),
            new ShortcutAction("subsync", "Auto subtitle sync", ShortcutCategory.Subtitles).WithKeywords("timing delay align"),
            new ShortcutAction("subload", "Load subtitle file", ShortcutCategory.Subtitles).WithKeywords("srt ass external subtitle"),
            new ShortcutAction("subonline", "Browse online subtitles", ShortcutCategory.Subtitles).WithKeywords("online subsource subdl download arabic english srt"),

            // Window & Tools
            new ShortcutAction("fullscreen", "Fullscreen", ShortcutCategory.WindowTools, Keys.F),
            new ShortcutAction("pin", "Pin / Always on top", ShortcutCategory.WindowTools).WithKeywords("mini player on top float"),
            new ShortcutAction("lockshape", "Lock window to video shape", ShortcutCategory.WindowTools).WithKeywords("aspect ratio resize"),
            new ShortcutAction("cast", "Cast screen", ShortcutCategory.WindowTools).WithKeywords("miracast wireless display tv"),
            new ShortcutAction("open", "Open a video", ShortcutCategory.WindowTools, Keys.Control | Keys.O),
            new ShortcutAction("openstream", "Open stream", ShortcutCategory.WindowTools, Keys.Control | Keys.Shift | Keys.O),
            new ShortcutAction("closevideo", "Close video", ShortcutCategory.WindowTools, Keys.Control | Keys.W),
            new ShortcutAction("settings", "Settings", ShortcutCategory.WindowTools, Keys.Control | Keys.Oemcomma),

            // Editor
            new ShortcutAction("edit", "Open or close the editor", ShortcutCategory.Editor, Keys.E),
            new ShortcutAction("markin", "Set start", ShortcutCategory.Editor, Keys.OemOpenBrackets),
            new ShortcutAction("markout", "Set end", ShortcutCategory.Editor, Keys.OemCloseBrackets),
            new ShortcutAction("split", "Split at the playhead", ShortcutCategory.Editor, Keys.X),
            new ShortcutAction("keep", "Keep or cut the part", ShortcutCategory.Editor, Keys.K),
            new ShortcutAction("delpart", "Delete the part", ShortcutCategory.Editor, Keys.Delete),
            new ShortcutAction("undo", "Undo", ShortcutCategory.Editor, Keys.Control | Keys.Z),
            new ShortcutAction("redo", "Redo", ShortcutCategory.Editor, Keys.Control | Keys.Y, Keys.Control | Keys.Shift | Keys.Z),
            new ShortcutAction("crop", "Crop", ShortcutCategory.Editor, Keys.C),
            new ShortcutAction("snapkf", "Snap to keyframes", ShortcutCategory.Editor),
            new ShortcutAction("export", "Export or shrink", ShortcutCategory.Editor, Keys.Control | Keys.E),
            new ShortcutAction("exitedit", "Exit the editor", ShortcutCategory.Editor),
        };

        readonly Dictionary<string, List<Keys>> map = new Dictionary<string, List<Keys>>();

        public ShortcutMap() => Reset();

        public static ShortcutAction Action(string id) => Actions.FirstOrDefault(a => a.Id == id);

        public static IEnumerable<ShortcutAction> InCategory(ShortcutCategory cat) => Actions.Where(a => a.Category == cat);

        public static string LabelFor(string id, int seekShort, int seekLong) => LabelFor(id, seekShort, seekLong, 10);

        public static string LabelFor(string id, int seekShort, int seekLong, int zoomStep)
        {
            switch (id)
            {
                case "back": return "Back " + seekShort + (seekShort == 1 ? " second" : " seconds");
                case "forward": return "Forward " + seekShort + (seekShort == 1 ? " second" : " seconds");
                case "back30": return "Back " + seekLong + (seekLong == 1 ? " second" : " seconds");
                case "forward30": return "Forward " + seekLong + (seekLong == 1 ? " second" : " seconds");
                case "zoomin": return "Zoom in (" + zoomStep + "%)";
                case "zoomout": return "Zoom out (" + zoomStep + "%)";
                default: return Action(id)?.Label ?? id;
            }
        }

        public IReadOnlyList<Keys> Get(string id) => map.TryGetValue(id, out var l) ? (IReadOnlyList<Keys>)l : new Keys[0];

        public bool IsUnassigned(string id) => Get(id).Count == 0;

        // the action a key press runs, or null (the first in the list wins if a hand-edited file repeats a key)
        public string Find(Keys k) => k == Keys.None ? null : Actions.FirstOrDefault(a => map[a.Id].Contains(k))?.Id;

        // another action already using this key, or null
        public string UsedBy(Keys k, string except) => k == Keys.None ? null : Actions.FirstOrDefault(a => a.Id != except && map[a.Id].Contains(k))?.Id;

        // give the action this one key (or Keys.None to unassign), taking it away from whatever had it
        public void Assign(string id, Keys k)
        {
            if (!map.ContainsKey(id)) return;
            if (k == Keys.None) { Clear(id); return; }
            if (!CanBind(k)) return;
            foreach (var l in map.Values) l.Remove(k);
            map[id] = new List<Keys> { k };
        }

        public void Clear(string id) { if (map.ContainsKey(id)) map[id] = new List<Keys>(); }

        public void Reset() { foreach (var a in Actions) map[a.Id] = a.Defaults.ToList(); }

        public bool IsDefault(string id) => Action(id) is ShortcutAction a && map[id].SequenceEqual(a.Defaults);
        public bool AllDefault => Actions.All(a => IsDefault(a.Id));

        // true when one of the action's keys also belongs to another action
        public bool Clashes(string id) => Get(id).Any(k => UsedBy(k, id) != null);

        // "Shift+Left or J", "" when nothing is bound
        public string Text(string id) => string.Join(" or ", Get(id).Select(Show));

        // Display label in Settings > Shortcuts: "Unassigned" when nothing is bound
        public string DisplayText(string id)
        {
            string t = Text(id);
            return t.Length > 0 ? t : "Unassigned";
        }

        // the value written to settings.ini, and reading it back
        public string Stored(string id) => string.Join(",", Get(id).Select(Name));

        public void Load(string id, string value)
        {
            if (!map.ContainsKey(id)) return;
            string trimmed = (value ?? "").Trim();
            if (trimmed.Length == 0 || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("unassigned", StringComparison.OrdinalIgnoreCase))
            {
                Clear(id);
                return;
            }
            var keys = new List<Keys>();
            foreach (var part in trimmed.Split(','))
                if (TryParse(part, out var k) && !keys.Contains(k)) keys.Add(k);
            if (keys.Count > 0) map[id] = keys;      // a line we can't read keeps the default
        }

        public static bool IsModifierOnly(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.None: case Keys.ShiftKey: case Keys.ControlKey: case Keys.Menu:
                case Keys.LShiftKey: case Keys.RShiftKey: case Keys.LControlKey: case Keys.RControlKey: case Keys.LMenu: case Keys.RMenu:
                case Keys.LWin: case Keys.RWin: return true;
                default: return false;
            }
        }

        // Esc cancels, plain Backspace clears and Alt+F4 closes the window: those stay what they are
        public static bool CanBind(Keys k) =>
            !IsModifierOnly(k) && (k & Keys.KeyCode) != Keys.Escape && k != Keys.Back && k != (Keys.Alt | Keys.F4);

        // ---------------------------------------------------------------- names
        sealed class KeyName
        {
            public readonly Keys Key; public readonly string Stored, Shown;
            public KeyName(Keys k, string stored, string shown = null) { Key = k; Stored = stored; Shown = shown ?? stored; }
        }

        static readonly KeyName[] Names =
        {
            new KeyName(Keys.Space, "Space"), new KeyName(Keys.PageUp, "PageUp"), new KeyName(Keys.PageDown, "PageDown"),
            new KeyName(Keys.Enter, "Enter"), new KeyName(Keys.Back, "Backspace"), new KeyName(Keys.Delete, "Delete"), new KeyName(Keys.Escape, "Esc"), new KeyName(Keys.Tab, "Tab"),
            new KeyName(Keys.CapsLock, "CapsLock"), new KeyName(Keys.PrintScreen, "PrintScreen"),
            new KeyName(Keys.OemPeriod, "Period", "."), new KeyName(Keys.Oemcomma, "Comma", ","),
            new KeyName(Keys.Oemplus, "Plus", "="), new KeyName(Keys.OemMinus, "Minus", "-"),
            new KeyName(Keys.OemSemicolon, "Semicolon", ";"), new KeyName(Keys.OemQuestion, "Slash", "/"),
            new KeyName(Keys.Oemtilde, "Backtick", "`"), new KeyName(Keys.OemOpenBrackets, "LeftBracket", "["),
            new KeyName(Keys.OemCloseBrackets, "RightBracket", "]"), new KeyName(Keys.OemPipe, "Backslash", "\\"),
            new KeyName(Keys.OemQuotes, "Quote", "'"), new KeyName(Keys.Add, "NumPlus", "Num +"), new KeyName(Keys.Subtract, "NumMinus", "Num -"),
            new KeyName(Keys.Multiply, "NumStar", "Num *"), new KeyName(Keys.Divide, "NumSlash", "Num /"),
            new KeyName(Keys.XButton1, "Mouse4", "Mouse 4"), new KeyName(Keys.XButton2, "Mouse5", "Mouse 5"),
        };

        // a side mouse button as a key (Keys.None for any other button); add the modifiers held yourself
        public static Keys FromMouse(MouseButtons b) => b == MouseButtons.XButton1 ? Keys.XButton1 : b == MouseButtons.XButton2 ? Keys.XButton2 : Keys.None;

        static string Modifiers(Keys k) => ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Alt) != 0 ? "Alt+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "");

        static string Base(Keys code, bool shown)
        {
            var n = Names.FirstOrDefault(x => x.Key == code);
            if (n != null) return shown ? n.Shown : n.Stored;
            if (code >= Keys.D0 && code <= Keys.D9) return ((int)(code - Keys.D0)).ToString();
            if (code >= Keys.NumPad0 && code <= Keys.NumPad9) return (shown ? "Num " : "Num") + (int)(code - Keys.NumPad0);
            return code.ToString();
        }

        public static string Name(Keys k) => k == Keys.None ? "" : Modifiers(k) + Base(k & Keys.KeyCode, false);
        public static string Show(Keys k) => k == Keys.None ? "Unassigned" : Modifiers(k) + Base(k & Keys.KeyCode, true);

        public static bool TryParse(string text, out Keys key)
        {
            key = Keys.None;
            var parts = (text ?? "").Trim().Split('+');
            if (parts.Length == 0) return false;
            Keys mods = Keys.None;
            for (int i = 0; i < parts.Length - 1; i++)
                switch (parts[i].Trim().ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= Keys.Control; break;
                    case "alt": mods |= Keys.Alt; break;
                    case "shift": mods |= Keys.Shift; break;
                    default: return false;
                }
            string last = parts[parts.Length - 1].Trim();
            if (last.Length == 0) return false;
            Keys code;
            var n = Names.FirstOrDefault(x => x.Stored.Equals(last, StringComparison.OrdinalIgnoreCase) || x.Shown.Equals(last, StringComparison.OrdinalIgnoreCase));
            if (n != null) code = n.Key;
            else if (last.Length == 1 && char.IsDigit(last[0])) code = Keys.D0 + (last[0] - '0');
            else if (last.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && last.Length == 4 && char.IsDigit(last[3])) code = Keys.NumPad0 + (last[3] - '0');
            else if (char.IsDigit(last[0]) || !Enum.TryParse(last, true, out code) || (code & Keys.Modifiers) != 0) return false;
            if (!CanBind(mods | code)) return false;
            key = mods | code;
            return true;
        }
    }
}
