using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // What is on each Settings page. A row's Key is also its hit area (segments, swatches and shortcuts add a suffix).
    sealed partial class SettingsForm
    {
        public static readonly KeyValuePair<string, string>[] PageNames =
        {
            Pair("general", "General"), Pair("bar", "Bar and controls"), Pair("playback", "Playback"),
            Pair("subtitles", "Subtitles"), Pair("anime", "Anime"), Pair("tracking", "Tracking"), Pair("shortcuts", "Shortcuts"),
        };

        static KeyValuePair<string, string> Pair(string k, string v) => new KeyValuePair<string, string>(k, v);

        enum RowKind { Switch, Segments, Pick, Slider, Swatches, Accents, Buttons, Shortcut, Note }

        sealed class Button_ { public string Key, Text; public bool Primary; public Func<bool> Enabled; }

        sealed class Row
        {
            public RowKind Kind;
            public string Key, Label, Hint;
            public Func<string> Value;                       // Segments: the chosen option; Pick, Slider, Note: the text shown
            public KeyValuePair<string, string>[] Options;   // Segments
            public int SegmentWidth = 78;
            public Color[] Colors;                           // Swatches, Accents
            public Func<Color> Picked;
            public Button_[] Buttons;
            public Func<bool> Off;                           // greyed out: shown dim, can't be clicked
        }

        sealed class Group
        {
            public string Title;
            public Func<string> Badge;
            public List<Row> Rows = new List<Row>();
        }

        sealed class Switch_ { public Func<bool> Get; public Action<bool> Set; }
        // Centred: the fill grows from the middle (0) either way, and a double click goes back to it
        sealed class Slider_ { public double Min, Max, Step; public Func<double> Get; public Action<double> Set; public bool Centred; }

        Dictionary<string, Switch_> switches;
        Dictionary<string, Slider_> sliders;

        Dictionary<string, Switch_> Switches
        {
            get
            {
                if (switches != null) return switches;
                Switch_ On(Func<bool> get, Action<bool> set) => new Switch_ { Get = get, Set = set };
                return switches = new Dictionary<string, Switch_>
                {
                    { "showskip", On(() => st.ShowSkip, v => st.ShowSkip = v) },
                    { "showanime4k", On(() => st.ShowAnime4K, v => st.ShowAnime4K = v) },
                    { "showcompare", On(() => st.ShowCompare, v => st.ShowCompare = v) },
                    { "showbars", On(() => st.ShowBarsButton, v => st.ShowBarsButton = v) },
                    { "showedit", On(() => st.ShowEdit, v => st.ShowEdit = v) },
                    { "showqueue", On(() => st.ShowQueue, v => st.ShowQueue = v) },
                    { "showcopy", On(() => st.ShowCopy, v => st.ShowCopy = v) },
                    { "showspeed", On(() => st.ShowSpeed, v => st.ShowSpeed = v) },
                    { "chapterticks", On(() => st.ChapterTicks, v => st.ChapterTicks = v) },
                    { "seekpreview", On(() => st.SeekPreview, v => st.SeekPreview = v) },
                    { "newwindow", On(() => st.NewWindow, v => st.NewWindow = v) },
                    { "taskbarbuttons", On(() => st.TaskbarButtons, v => st.TaskbarButtons = v) },
                    { "lockshape", On(() => st.LockVideoShape, v => st.LockVideoShape = v) },
                    { "blackbars", On(() => st.BlackBars, v => st.BlackBars = v) },
                    { "smoothmotion", On(() => st.SmoothMotion, v => st.SmoothMotion = v) },
                    { "resume", On(() => st.ResumePlayback, v => st.ResumePlayback = v) },
                    { "hold2x", On(() => st.Hold2x, v => st.Hold2x = v) },
                    { "autoskipintro", On(() => st.AutoSkipIntro, v => st.AutoSkipIntro = v) },
                    { "autoskipoutro", On(() => st.AutoSkipOutro, v => st.AutoSkipOutro = v) },
                    { "aniskip", On(() => st.AniSkip, v => st.AniSkip = v) },
                    { "aniskipask", On(() => st.AniSkipAsk, v => st.AniSkipAsk = v) },
                    { "foldermenu", On(() => st.FolderMenu, v => { st.FolderMenu = v; FileAssoc.SetFolderMenu(Application.ExecutablePath, v); }) },
                    { "discordposter", On(() => st.DiscordPoster, v => st.DiscordPoster = v) },
                    { "discordeptitle", On(() => st.DiscordEpisodeTitle, v => st.DiscordEpisodeTitle = v) },
                    { "trackwatching", On(() => st.TrackWatching, v => st.TrackWatching = v) },
                    { "trackanilist", On(() => st.TrackAniList, v => st.TrackAniList = v) },
                    { "trackmal", On(() => st.TrackMal, v => st.TrackMal = v) },
                    { "discordrpc", On(() => DiscordConfigured && st.DiscordRpc, v => { if (DiscordConfigured) st.DiscordRpc = v; }) },
                    { "subbox", On(() => st.Subs.Box, v => st.Subs.Box = v) },
                    { "forceass", On(() => st.Subs.ForceAss, v => st.Subs.ForceAss = v) },
                    { "autosyncsubs", On(() => st.AutoSyncSubs, v => st.AutoSyncSubs = v) },
                };
            }
        }

        Dictionary<string, Slider_> Sliders
        {
            get
            {
                if (sliders != null) return sliders;
                Slider_ Of(double min, double max, double step, Func<double> get, Action<double> set) => new Slider_ { Min = min, Max = max, Step = step, Get = get, Set = set };
                sliders = new Dictionary<string, Slider_>
                {
                    { "hidedelay", Of(Settings.MinHideDelay, Settings.MaxHideDelay, 0.5, () => st.HideDelay, v => st.HideDelay = v) },
                    { "scrollstep", Of(Settings.MinScrollStep, Settings.MaxScrollStep, 1, () => st.ScrollStep, v => st.ScrollStep = (int)v) },
                    { "seekshort", Of(Settings.MinSeekShort, Settings.MaxSeekShort, 1, () => st.SeekShort, v => st.SeekShort = (int)v) },
                    { "seeklong", Of(Settings.MinSeekLong, Settings.MaxSeekLong, 5, () => st.SeekLong, v => st.SeekLong = (int)v) },
                    { "trackpercent", Of(50, 100, 5, () => st.TrackPercent, v => st.TrackPercent = (int)v) },
                    { "trackminutes", Of(0, 20, 1, () => st.TrackMinMinutes, v => st.TrackMinMinutes = (int)v) },
                    { "introskip", Of(Settings.MinSkipSeconds, Settings.MaxSkipSeconds, 5, () => st.SkipSeconds, v => st.SkipSeconds = (int)v) },
                    { "subsize", Of(SubtitleStyle.MinSize, SubtitleStyle.MaxSize, 2, () => st.Subs.Size, v => st.Subs.Size = (int)v) },
                    { "subpos", Of(SubtitleStyle.MinPosition, SubtitleStyle.MaxPosition, 1, () => st.Subs.Position, v => st.Subs.Position = (int)v) },
                    { "suboutline", Of(0, SubtitleStyle.MaxEdge, 0.5, () => st.Subs.Outline, v => st.Subs.Outline = v) },
                    { "subshadow", Of(0, SubtitleStyle.MaxEdge, 0.5, () => st.Subs.Shadow, v => st.Subs.Shadow = v) },
                };
                foreach (var name in PictureAdjust.Names)
                {
                    string n = name;
                    var picture = Of(PictureAdjust.Min, PictureAdjust.Max, 1, () => PictureAdjust.Get(st, n), v => PictureAdjust.Set(st, n, (int)Math.Round(v)));
                    picture.Centred = true;
                    sliders.Add(n, picture);
                }
                return sliders;
            }
        }

        static Row Toggle_(string key, string label, string hint = null, Func<bool> off = null) => new Row { Kind = RowKind.Switch, Key = key, Label = label, Hint = hint, Off = off };
        static Row Slide(string key, string label, Func<string> value) => new Row { Kind = RowKind.Slider, Key = key, Label = label, Value = value };
        static Row Pick(string key, string label, Func<string> value) => new Row { Kind = RowKind.Pick, Key = key, Label = label, Value = value };
        static Row Note(Func<string> text, string key = null) => new Row { Kind = RowKind.Note, Key = key, Value = text };
        static Row Segments(string key, string label, int width, Func<string> chosen, params KeyValuePair<string, string>[] options) =>
            new Row { Kind = RowKind.Segments, Key = key, Label = label, SegmentWidth = width, Value = chosen, Options = options };
        static Row Buttons(params Button_[] b) => new Row { Kind = RowKind.Buttons, Buttons = b };
        static Button_ Btn(string key, string text, bool primary = false) => new Button_ { Key = key, Text = text, Primary = primary };
        Row PictureSlider(string key, string label) => Slide(key, label, () => PictureAdjust.Format(PictureAdjust.Get(st, key)));
        static Group Card(string title, params Row[] rows) => new Group { Title = title, Rows = rows.ToList() };

        static string Seconds(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "s";

        bool DiscordConfigured => DiscordRpc.IsConfiguredWith(st.DiscordClientId);

        void PromptDiscordClientId()
        {
            const string DevUrl = "https://discord.com/developers/applications";
            using (var dlg = new Form
            {
                Text = "Discord setup",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                ShowIcon = false,
                StartPosition = FormStartPosition.CenterParent,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = Theme.Bg,
                ForeColor = Theme.Text,
                ClientSize = new Size(S(420), S(186)),
                TopMost = TopMost,
            })
            using (var fBody = Theme.Ui(9.5f, s))
            using (var fSmall = Theme.Ui(8.75f, s))
            using (var fBtn = Theme.UiSemi(9.25f, s))
            {
                dlg.HandleCreated += (o, e) => Theme.ApplyTitleBar(dlg.Handle);

                var lbl = new Label
                {
                    Text = "Paste your Discord Application ID below. You can create one at:",
                    Font = fBody, ForeColor = Theme.Text, BackColor = Theme.Bg,
                    Location = new Point(S(18), S(16)), Size = new Size(S(384), S(24)),
                };
                var link = new LinkLabel
                {
                    Text = DevUrl,
                    Font = fSmall, BackColor = Theme.Bg,
                    LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover, VisitedLinkColor = Theme.Accent,
                    LinkBehavior = LinkBehavior.HoverUnderline,
                    Location = new Point(S(18), S(42)), Size = new Size(S(384), S(22)),
                };
                link.LinkClicked += (o, e) => Log.Safe(() => Process.Start(new ProcessStartInfo(DevUrl) { UseShellExecute = true }));

                var box = new TextBox
                {
                    Text = st.DiscordClientId ?? "",
                    Font = fBody, BackColor = Theme.Card, ForeColor = Theme.Text,
                    BorderStyle = BorderStyle.FixedSingle,
                    Location = new Point(S(18), S(78)), Width = S(384),
                };

                var btnCancel = new Button
                {
                    Text = "Cancel", DialogResult = DialogResult.Cancel,
                    Font = fBtn, FlatStyle = FlatStyle.Flat, BackColor = Theme.CardHi, ForeColor = Theme.Text,
                    Location = new Point(S(230), S(132)), Size = new Size(S(82), S(32)), Cursor = Cursors.Hand,
                };
                btnCancel.FlatAppearance.BorderColor = Theme.Hairline;
                btnCancel.FlatAppearance.MouseOverBackColor = Theme.CardHover;

                var btnSave = new Button
                {
                    Text = "Save", DialogResult = DialogResult.OK,
                    Font = fBtn, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Theme.Ink,
                    Location = new Point(S(320), S(132)), Size = new Size(S(82), S(32)), Cursor = Cursors.Hand,
                };
                btnSave.FlatAppearance.BorderSize = 0;
                btnSave.FlatAppearance.MouseOverBackColor = Theme.AccentHover;

                dlg.Controls.AddRange(new Control[] { lbl, link, box, btnCancel, btnSave });
                dlg.AcceptButton = btnSave;
                dlg.CancelButton = btnCancel;
                dlg.Shown += (o, e) => { box.Focus(); box.SelectAll(); };

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string id = (box.Text ?? "").Trim();
                    if (!string.IsNullOrEmpty(id))
                    {
                        st.DiscordClientId = id;
                        st.DiscordRpc = true;
                        Applied();
                    }
                }
            }
        }

        string WatchNote()
        {
            switch (st.Watch)
            {
                case WatchMode.Sub: return "Japanese or original audio, with full subtitles in your language. Signs and songs tracks are passed over.";
                case WatchMode.Dub: return "Audio in your dub language, with signs and songs subtitles only, otherwise none.";
                default: return "Your audio and subtitle languages, when a video has them. Auto leaves the pick to the player.";
            }
        }

        IEnumerable<Group> Groups(string page)
        {
            switch (page)
            {
                case "bar":
                    yield return Card("Bar buttons",
                        Toggle_("showskip", "Skip intro", "Off: the keyboard shortcut and the More menu still skip"),
                        Toggle_("showanime4k", "Anime4K pill"),
                        Toggle_("showcompare", "Hold to compare"),
                        Toggle_("showbars", "Remove black bars"),
                        Toggle_("showedit", "Edit video", "The film button beside Settings at the top; it opens and closes the editor"),
                        Toggle_("showqueue", "Up next queue"),
                        Toggle_("showcopy", "Copy frame"),
                        Toggle_("showspeed", "Speed"));
                    yield return Card("Seek bar",
                        Toggle_("chapterticks", "Chapter marks"),
                        Toggle_("seekpreview", "Seek bar preview", "Shows a thumbnail while hovering the seek bar"));
                    yield return Card("Hiding",
                        Slide("hidedelay", "Hide the bars after the mouse rests", () => Seconds(st.HideDelay)),
                        Note(() => "They show while the mouse moves over the video, and leave at once when it leaves Blend."));
                    break;

                case "playback":
                    yield return Card("Video",
                        Segments("anime4k", "Anime4K preset", 84, () => Anime4K.Name(st.Anime4K), Anime4K.All.Select(m => Pair(Anime4K.Name(m), Anime4K.Label(m))).ToArray()),
                        Toggle_("blackbars", "Remove black bars", "Applies to every video"),
                        Toggle_("smoothmotion", "Smooth motion", "Blends frames to match your screen"),
                        Note(() => "Works best while Blend is focused (Windows may throttle background windows)."));
                    yield return Card("Picture",
                        PictureSlider("brightness", "Brightness"),
                        PictureSlider("contrast", "Contrast"),
                        PictureSlider("saturation", "Saturation"),
                        PictureSlider("gamma", "Gamma / Tone"),
                        PictureSlider("hue", "Hue"),
                        Note(() => "Changes show on the video as you drag, for every video. Double-click a slider to put it back to 0."),
                        Buttons(new Button_ { Key = "picturereset", Text = "Reset to default", Enabled = () => !PictureAdjust.IsDefault(st) }));
                    yield return Card("Controls",
                        Toggle_("resume", "Resume where you left off", "Remembers your spot in each video"),
                        Toggle_("hold2x", "Hold for 2x speed", "Hold the mouse on the video, or a side button"),
                        Slide("scrollstep", "Volume per scroll notch", () => st.ScrollStep + "%"),
                        Slide("seekshort", "Short seek (Left / Right)", () => st.SeekShort + "s"),
                        Slide("seeklong", "Long seek (Shift+Left / Right, J / L)", () => st.SeekLong + "s"),
                        Segments("zoomstep", "Zoom step", 56, () => st.ZoomStep.ToString(CultureInfo.InvariantCulture), Pair("2", "2%"), Pair("5", "5%"), Pair("10", "10%"), Pair("25", "25%")));
                    yield return Card("Intro and outro",
                        Toggle_("autoskipintro", "Auto-skip intro", "Found from chapter names and lengths, with Undo"),
                        Toggle_("autoskipoutro", "Auto-skip outro"),
                        Toggle_("aniskip", "Find intro and outro times online (AniSkip)", "Sends the anime title to aniskip.com when a file has no chapters"),
                        Toggle_("aniskipask", "Ask me which anime it is when AniSkip can't tell", "A pop-up with a search bar: pick the anime or rename the folder", () => !st.AniSkip),
                        Buttons(new Button_ { Key = "noaskreset", Text = "Reset folders I said no to", Enabled = () => Anime?.Folders?.NoAskCount > 0 }),
                        Slide("introskip", "Skip length without chapters", () => st.SkipSeconds + "s"));
                    yield return Card("Sub or dub",
                        Segments("watch", "Viewing mode", 78, () => TrackPicker.ModeName(st.Watch), Pair("sub", "Sub"), Pair("dub", "Dub"), Pair("custom", "Custom")),
                        Pick("audiolang", st.Watch == WatchMode.Custom ? "Audio language" : "Dub language", () => Languages.Name(st.AudioLang)),
                        Pick("sublang", "Subtitle language", () => Languages.Name(st.SubLang)),
                        Note(WatchNote),
                        Note(() => st.Watch == WatchMode.Custom ? "Applies right away. A track you pick in the player stays for that video."
                            : "Auto means English here. A track you pick in the player stays for that video."));
                    break;

                case "subtitles":
                    var style = Card("Subtitle style",
                        Pick("subfont", "Font", () => Subtitles.FontText(st.Subs.Font)),
                        Slide("subsize", "Size", () => st.Subs.Size.ToString()),
                        Slide("subpos", "Vertical position", () => Subtitles.PositionText(st.Subs.Position)),
                        new Row { Kind = RowKind.Swatches, Key = "subcolor", Label = "Text colour", Colors = Subtitles.TextColors, Picked = () => Theme.TryHex(st.Subs.Color, out var c) ? c : Color.White },
                        Slide("suboutline", "Outline", () => Subtitles.EdgeText(st.Subs.Outline)),
                        Slide("subshadow", "Shadow", () => Subtitles.EdgeText(st.Subs.Shadow)),
                        Toggle_("subbox", "Background box"));
                    yield return style;
                    yield return Card("Styled subtitles",
                        Toggle_("forceass", "Force style on .ASS"),
                        Note(() => "Off keeps styled anime subtitles and signs exactly as they were made."),
                        Buttons(Btn("subreset", "Reset style")));
                    yield return Card("Timing",
                        Toggle_("autosyncsubs", "Auto-sync subtitles", "Lines subtitles up with the speech when a video opens, with Undo"),
                        Note(() => "Listens to the first 15 minutes with ffmpeg and only moves the timing (the file is never changed). Off by default."));
                    break;

                case "anime":
                case "tracking":
                    foreach (var g in AnimeGroups(page)) yield return g;
                    break;

                case "shortcuts":
                    var keys = Card("Player");
                    keys.Rows.Add(Note(() => "Click a shortcut, then press the new keys. Esc cancels, Backspace clears. They work while Blend is focused, and Esc always leaves fullscreen. The right-click menu shows them too."));
                    foreach (var a in ShortcutMap.Actions.Where(x => !x.Editor)) keys.Rows.Add(new Row { Kind = RowKind.Shortcut, Key = a.Id, Label = ShortcutMap.LabelFor(a.Id, st.SeekShort, st.SeekLong, st.ZoomStep) });
                    yield return keys;
                    var edit = Card("Editor");
                    edit.Rows.Add(Note(() => "These work while the editor is open. Esc closes the crop frame, then the editor, and Backspace deletes a part too."));
                    foreach (var a in ShortcutMap.Actions.Where(x => x.Editor)) edit.Rows.Add(new Row { Kind = RowKind.Shortcut, Key = a.Id, Label = a.Label });
                    edit.Rows.Add(Buttons(Btn("keysreset", "Reset all to defaults")));
                    yield return edit;
                    break;

                default:
                    yield return Card("Look",
                        Segments("theme", "Theme", 78, () => Theme.ModeName(Theme.Mode), Pair("dark", "Dark"), Pair("oled", "OLED")),
                        new Row { Kind = RowKind.Accents, Key = "accent", Colors = Theme.Presets, Picked = () => Theme.Accent });
                    yield return Card("Windows",
                        Toggle_("newwindow", "Open each video in its own window", "Off reuses the open window"),
                        Toggle_("lockshape", "Lock window to video shape", "Keeps the window at the video's shape when resizing; hold Shift to resize freely"),
                        Toggle_("taskbarbuttons", "Taskbar preview buttons", "Previous, Play/Pause and Next under Blend's taskbar preview"));
                    yield return Card("Discord",
                        Toggle_("discordrpc", "Show what I'm watching on Discord",
                            DiscordConfigured ? "Shows the title and episode on Discord (never your file path)" : "Needs setup"),
                        Toggle_("discordposter", "Show the anime's poster", "Sends the anime title to AniList to find its cover", () => !st.DiscordRpc || !DiscordConfigured),
                        Toggle_("discordeptitle", "Show the episode title", "Looks it up on MyAnimeList by episode number", () => !st.DiscordRpc || !DiscordConfigured),
                        Segments("discordlink", "Anime page button", 78, () => DiscordLinkShown, Pair("mal", "MAL"), Pair("anilist", "AniList"), Pair("none", "None")),
                        Note(() => "Buttons: Get Minibar, plus the anime page above. Other people see them on your profile; your own Discord never shows them.", "discordbuttonsnote"));
                    bool on = isRegistered();
                    var player = Card("Video player",
                        Note(() => note ?? "Blend lists itself in Open with and in Default apps for mkv, mp4, webm and other video files. Only for your account, and Unregister undoes it.", "playernote"),
                        on ? Buttons(Btn("defaults", "Open Default apps"), Btn("unregister", "Unregister")) : Buttons(Btn("register", "Register as video player", true)));
                    player.Badge = () => isRegistered() ? "Registered" : "Not registered";
                    yield return player;
                    break;
            }
        }
    }
}
