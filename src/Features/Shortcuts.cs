using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    sealed class ShortcutAction
    {
        public readonly string Id, Label;
        public readonly Keys[] Defaults;
        public bool Editor;                     // an editor action: works while the editor is open
        public ShortcutAction(string id, string label, params Keys[] defaults) { Id = id; Label = label; Defaults = defaults; }
        public ShortcutAction InEditor() { Editor = true; return this; }
    }

    // Blend's in-window keys: what each action is bound to (pure, tested). They only work while Blend is focused.
    // Esc is not in the list: it always leaves fullscreen, and cancels while a new key is being picked.
    sealed class ShortcutMap
    {
        public static readonly ShortcutAction[] Actions =
        {
            new ShortcutAction("play", "Play or pause", Keys.Space),
            new ShortcutAction("skipintro", "Skip intro", Keys.S),
            new ShortcutAction("back", "Back 5 seconds", Keys.Left),
            new ShortcutAction("forward", "Forward 5 seconds", Keys.Right),
            new ShortcutAction("back30", "Back 30 seconds", Keys.Shift | Keys.Left, Keys.J),
            new ShortcutAction("forward30", "Forward 30 seconds", Keys.Shift | Keys.Right, Keys.L),
            new ShortcutAction("nextchapter", "Next chapter", Keys.PageDown, Keys.Tab),
            new ShortcutAction("prevchapter", "Previous chapter", Keys.PageUp, Keys.Shift | Keys.Tab),
            new ShortcutAction("framenext", "Next frame", Keys.OemPeriod),
            new ShortcutAction("frameprev", "Previous frame", Keys.Oemcomma),
            new ShortcutAction("volup", "Volume up", Keys.Up),
            new ShortcutAction("voldown", "Volume down", Keys.Down),
            new ShortcutAction("mute", "Mute"),
            new ShortcutAction("fullscreen", "Fullscreen", Keys.F),
            new ShortcutAction("nextvideo", "Next video"),
            new ShortcutAction("prevvideo", "Previous video"),
            new ShortcutAction("blackbars", "Remove black bars"),
            new ShortcutAction("copy", "Copy frame", Keys.Control | Keys.C),
            new ShortcutAction("copysubs", "Copy frame with subtitles"),
            new ShortcutAction("open", "Open a video", Keys.Control | Keys.O),
            new ShortcutAction("openstream", "Open stream", Keys.Control | Keys.Shift | Keys.O),
            new ShortcutAction("closevideo", "Close video", Keys.Control | Keys.W),
            new ShortcutAction("queue", "Up next queue", Keys.Q),
            new ShortcutAction("shuffle", "Shuffle queue", Keys.Shift | Keys.S),
            new ShortcutAction("repeat", "Repeat mode", Keys.R),
            new ShortcutAction("settings", "Settings", Keys.Control | Keys.Oemcomma),
            new ShortcutAction("zoomin", "Zoom in", Keys.Control | Keys.Oemplus, Keys.Add),
            new ShortcutAction("zoomout", "Zoom out", Keys.Control | Keys.OemMinus, Keys.Subtract),
            new ShortcutAction("zoomreset", "Reset zoom", Keys.Control | Keys.D0, Keys.NumPad0),
            new ShortcutAction("speedup", "Speed +0.05x (wraps at 5x)", Keys.D),
            new ShortcutAction("speeddown", "Speed -0.05x", Keys.Shift | Keys.D),
            new ShortcutAction("speedreset", "Reset speed (1x)", Keys.Control | Keys.D),
            new ShortcutAction("edit", "Open or close the editor", Keys.E).InEditor(),
            new ShortcutAction("markin", "Set start", Keys.OemOpenBrackets).InEditor(),
            new ShortcutAction("markout", "Set end", Keys.OemCloseBrackets).InEditor(),
            new ShortcutAction("split", "Split at the playhead", Keys.X).InEditor(),
            new ShortcutAction("keep", "Keep or cut the part", Keys.K).InEditor(),
            new ShortcutAction("delpart", "Delete the part", Keys.Delete).InEditor(),
            new ShortcutAction("undo", "Undo", Keys.Control | Keys.Z).InEditor(),
            new ShortcutAction("redo", "Redo", Keys.Control | Keys.Y, Keys.Control | Keys.Shift | Keys.Z).InEditor(),
            new ShortcutAction("crop", "Crop", Keys.C).InEditor(),
            new ShortcutAction("snapkf", "Snap to keyframes").InEditor(),
            new ShortcutAction("export", "Export or shrink", Keys.Control | Keys.E).InEditor(),
            new ShortcutAction("exitedit", "Exit the editor").InEditor(),
        };

        readonly Dictionary<string, List<Keys>> map = new Dictionary<string, List<Keys>>();

        public ShortcutMap() => Reset();

        public static ShortcutAction Action(string id) => Actions.FirstOrDefault(a => a.Id == id);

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

        // the action a key press runs, or null (the first in the list wins if a hand-edited file repeats a key)
        public string Find(Keys k) => Actions.FirstOrDefault(a => map[a.Id].Contains(k))?.Id;

        // another action already using this key, or null
        public string UsedBy(Keys k, string except) => Actions.FirstOrDefault(a => a.Id != except && map[a.Id].Contains(k))?.Id;

        // give the action this one key, taking it away from whatever had it
        public void Assign(string id, Keys k)
        {
            if (!map.ContainsKey(id) || !CanBind(k)) return;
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

        // the value written to settings.ini, and reading it back
        public string Stored(string id) => string.Join(",", Get(id).Select(Name));

        public void Load(string id, string value)
        {
            if (!map.ContainsKey(id)) return;
            if (string.IsNullOrWhiteSpace(value)) { Clear(id); return; }
            var keys = new List<Keys>();
            foreach (var part in value.Split(','))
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
        };

        static string Modifiers(Keys k) => ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Alt) != 0 ? "Alt+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "");

        static string Base(Keys code, bool shown)
        {
            var n = Names.FirstOrDefault(x => x.Key == code);
            if (n != null) return shown ? n.Shown : n.Stored;
            if (code >= Keys.D0 && code <= Keys.D9) return ((int)(code - Keys.D0)).ToString();
            if (code >= Keys.NumPad0 && code <= Keys.NumPad9) return (shown ? "Num " : "Num") + (int)(code - Keys.NumPad0);
            return code.ToString();
        }

        public static string Name(Keys k) => Modifiers(k) + Base(k & Keys.KeyCode, false);
        public static string Show(Keys k) => Modifiers(k) + Base(k & Keys.KeyCode, true);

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
