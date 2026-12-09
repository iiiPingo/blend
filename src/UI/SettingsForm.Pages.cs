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
            Pair("general", "General"),
            Pair("playback", "Playback"),
            Pair("video", "Video & Audio"),
            Pair("discord", "Discord"),
            Pair("anime", "Anime & Tracking"),
            Pair("streaming", "Streaming"),
            Pair("shortcuts", "Shortcuts"),
        };

        static KeyValuePair<string, string> Pair(string k, string v) => new KeyValuePair<string, string>(k, v);

        enum RowKind { Switch, Segments, Pick, Slider, Swatches, Accents, Buttons, Shortcut, Input, Folder, Note }

        sealed class Button_ { public string Key, Text; public bool Primary; public Func<bool> Enabled; }

        sealed class Row
        {
            public RowKind Kind;
            public string Key, Label, Hint;
            public Func<string> Value;                       // Segments: the chosen option; Pick, Slider, Input, Note: the text shown
            public Action<string> SetText;                   // Input: called when edited text commits
            public KeyValuePair<string, string>[] Options;   // Segments
            public int SegmentWidth = 78;
            public Color[] Colors;                           // Swatches, Accents
            public Func<Color> Picked;
            public Button_[] Buttons;
            public Func<bool> Off;                           // greyed out: shown dim, can't be clicked
            public bool Prominent;                           // Note row: drawn in Theme.Text with a subtle top divider
            public bool Masked;                              // Input row: API key masked with Show/Hide + Clear buttons
            public bool Multiline;                           // Input row: multiline dark text box
        }

        sealed class Group
        {
            public string Title;
            public string SectionLabel;                      // shown muted on the right when displaying search results
            public Func<string> Badge;
            public Func<bool> BadgeActive;
            public List<Row> Rows = new List<Row>();
        }

        sealed class Switch_ { public Func<bool> Get; public Action<bool> Set; }
        // Centred: the fill grows from the middle (0) either way, and a double click goes back to it
        sealed class Slider_ { public double Min, Max, Step; public Func<double> Get; public Action<double> Set; public bool Centred; public Action LiveApply; }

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
                    { "autocheckupdates", On(() => st.AutoCheckUpdates, v => st.AutoCheckUpdates = v) },
                    { "smoothui", On(() => st.SmoothUi, v => { st.SmoothUi = v; Motion.SmoothUi = v; }) },
                    { "showskip", On(() => st.ShowSkip, v => st.ShowSkip = v) },
                    { "showanime4k", On(() => st.ShowAnime4K, v => st.ShowAnime4K = v) },
                    { "showanime4konbar", On(() => st.ShowAnime4KOnBar, v => st.ShowAnime4KOnBar = v) },
                    { "showcompare", On(() => st.ShowCompare, v => st.ShowCompare = v) },
                    { "showbars", On(() => st.ShowBarsButton, v => st.ShowBarsButton = v) },
                    { "showedit", On(() => st.ShowEdit, v => st.ShowEdit = v) },
                    { "keeporiginalonsave", On(() => st.KeepOriginalOnSave, v => st.KeepOriginalOnSave = v) },
                    { "showqueue", On(() => st.ShowQueue, v => st.ShowQueue = v) },
                    { "showcopy", On(() => st.ShowCopy, v => st.ShowCopy = v) },
                    { "showspeed", On(() => st.ShowSpeed, v => st.ShowSpeed = v) },
                    { "showrecent", On(() => st.ShowRecentlyPlayed, v => st.ShowRecentlyPlayed = v) },
                    { "showrecentthumbs", On(() => st.ShowRecentlyPlayedThumbs, v => st.ShowRecentlyPlayedThumbs = v) },
                    { "chapterticks", On(() => st.ChapterTicks, v => st.ChapterTicks = v) },
                    { "seekpreview", On(() => st.SeekPreview, v => st.SeekPreview = v) },
                    { "newwindow", On(() => st.NewWindow, v => st.NewWindow = v) },
                    { "taskbarbuttons", On(() => st.TaskbarButtons, v => st.TaskbarButtons = v) },
                    { "taskbarprogress", On(() => st.ShowTaskbarProgress, v => st.ShowTaskbarProgress = v) },
                    { "rememberzoomsession", On(() => st.RememberZoomInSession, v => st.RememberZoomInSession = v) },
                    { "lockshape", On(() => st.LockVideoShape, v => st.LockVideoShape = v) },
                    { "pinstay", On(() => st.PinStayInPlace, v => st.PinStayInPlace = v) },
                    { "screensharebar", On(() => st.ScreenShareProgressBar, v => st.ScreenShareProgressBar = v) },
                    { "blackbars", On(() => st.BlackBars, v => st.BlackBars = v) },
                    { "smoothmotion", On(() => st.SmoothMotion, v => st.SmoothMotion = v) },
                    { "nightmode", On(() => st.NightMode, v => st.NightMode = v) },
                    { "resume", On(() => st.ResumePlayback, v => st.ResumePlayback = v) },
                    { "hold2x", On(() => st.Hold2x, v => st.Hold2x = v) },
                    { "autoskipintro", On(() => st.AutoSkipIntro, v => st.AutoSkipIntro = v) },
                    { "autoskipoutro", On(() => st.AutoSkipOutro, v => st.AutoSkipOutro = v) },
                    { "aniskip", On(() => st.AniSkip, v => st.AniSkip = v) },
                    { "aniskipask", On(() => st.AniSkipAsk, v => st.AniSkipAsk = v) },
                    { "foldermenu", On(() => st.FolderMenu, v => { st.FolderMenu = v; FileAssoc.SetFolderMenu(Application.ExecutablePath, v); }) },
                    { "discordposter", On(() => st.DiscordPoster, v => st.DiscordPoster = v) },
                    { "folderposters", On(() => st.FolderPosters, v => st.FolderPosters = v) },
                    { "discordeptitle", On(() => st.DiscordEpisodeTitle, v => st.DiscordEpisodeTitle = v) },
                    { "trackwatching", On(() => st.TrackWatching, v => st.TrackWatching = v) },
                    { "trackanilist", On(() => st.TrackAniList, v => st.TrackAniList = v) },
                    { "trackmal", On(() => st.TrackMal, v => st.TrackMal = v) },
                    { "discordrpc", On(() => DiscordConfigured && st.DiscordRpc, v => { if (DiscordConfigured) st.DiscordRpc = v; }) },
                    { "subbox", On(() => st.Subs.Box, v => st.Subs.Box = v) },
                    { "forceass", On(() => st.Subs.ForceAss, v => st.Subs.ForceAss = v) },
                    { "autosyncsubs", On(() => st.AutoSyncSubs, v => st.AutoSyncSubs = v) },
                    { "autoloadstreamsubs", On(() => st.AutoLoadStreamSubtitles, v => st.AutoLoadStreamSubtitles = v) },
                    { "streaming", On(() => st.Streaming, v => st.Streaming = v) },
                    { "hideanimeinmovies", On(() => st.HideAnimeInMovies, v => st.HideAnimeInMovies = v) },
                    { "doh", On(() => st.DohEnabled, v => st.DohEnabled = v) },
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
                for (int i = 0; i < AudioFx.BandCount; i++)
                {
                    int idx = i;
                    var band = Of(AudioFx.MinDb, AudioFx.MaxDb, AudioFx.DbStep, () => st.EqBands[idx], v => AudioFx.SetBand(st, idx, v));
                    band.Centred = true;
                    band.LiveApply = () => audioChanged?.Invoke();
                    sliders.Add("eq:" + idx.ToString(CultureInfo.InvariantCulture), band);
                }
                var balance = Of(AudioFx.MinBalance, AudioFx.MaxBalance, 1, () => st.AudioBalance, v => st.AudioBalance = (int)Math.Round(v));
                balance.Centred = true;
                balance.LiveApply = () => audioChanged?.Invoke();
                sliders.Add("audiobalance", balance);
                return sliders;
            }
        }

        static Row Toggle_(string key, string label, string hint = null, Func<bool> off = null) => new Row { Kind = RowKind.Switch, Key = key, Label = label, Hint = hint, Off = off };
        static Row Slide(string key, string label, Func<string> value) => new Row { Kind = RowKind.Slider, Key = key, Label = label, Value = value };
        static Row Pick(string key, string label, Func<string> value, string hint = null) => new Row { Kind = RowKind.Pick, Key = key, Label = label, Value = value, Hint = hint };
        static Row Input(string key, string label, Func<string> value, Action<string> set, string hint = null) =>
            new Row { Kind = RowKind.Input, Key = key, Label = label, Value = value, SetText = set, Hint = hint };
        static Row MaskedInput(string key, string label, Func<string> value, Action<string> set, string hint = null) =>
            new Row { Kind = RowKind.Input, Key = key, Label = label, Value = value, SetText = set, Hint = hint, Masked = true };
        static Row MultilineInput(string key, string label, Func<string> value, Action<string> set, string hint = null) =>
            new Row { Kind = RowKind.Input, Key = key, Label = label, Value = value, SetText = set, Hint = hint, Multiline = true };
        static Row Folder(string key, string label, Func<string> value, string hint = null) =>
            new Row { Kind = RowKind.Folder, Key = key, Label = label, Value = value, Hint = hint };
        static Row Note(Func<string> text, string key = null, bool prominent = false) => new Row { Kind = RowKind.Note, Key = key, Value = text, Prominent = prominent };
        static Row Segments(string key, string label, int width, Func<string> chosen, params KeyValuePair<string, string>[] options) =>
            new Row { Kind = RowKind.Segments, Key = key, Label = label, SegmentWidth = width, Value = chosen, Options = options };
        static Row SegmentsHint(string key, string label, string hint, int width, Func<string> chosen, params KeyValuePair<string, string>[] options) =>
            new Row { Kind = RowKind.Segments, Key = key, Label = label, Hint = hint, SegmentWidth = width, Value = chosen, Options = options };
        static Row Buttons(params Button_[] b) => new Row { Kind = RowKind.Buttons, Buttons = b };
        static Button_ Btn(string key, string text, bool primary = false) => new Button_ { Key = key, Text = text, Primary = primary };
        Row PictureSlider(string key, string label) => Slide(key, label, () => PictureAdjust.Format(PictureAdjust.Get(st, key)));
        static Group Card(string title, params Row[] rows) => new Group { Title = title, Rows = rows.ToList() };

        static string Seconds(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "s";

        static string OsdKey(double v)
        {
            foreach (var p in Settings.OsdPresets)
                if (Math.Abs(v - p) < 0.05) return p.ToString("0.##", CultureInfo.InvariantCulture);
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }

        bool DiscordConfigured => DiscordRpc.IsConfiguredWith(st.DiscordClientId);

        void PromptDiscordClientId()
        {
            using (var dlg = new DiscordSetupForm(s, st.DiscordClientId) { TopMost = TopMost })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string id = dlg.ClientId;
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
                case "playback":
                    yield return Card("Playback & controls",
                        Toggle_("resume", "Resume where you left off", "Remembers your spot in each video"),
                        Toggle_("hold2x", "Hold for 2x speed", "Hold the mouse on the video, or a side button"),
                        Slide("scrollstep", "Volume per scroll notch", () => st.ScrollStep + "%"),
                        Slide("seekshort", "Short seek (Left / Right)", () => st.SeekShort + "s"),
                        Slide("seeklong", "Long seek (Shift+Left / Right, J)", () => st.SeekLong + "s"),
                        Segments("zoomstep", "Zoom step", 56, () => st.ZoomStep.ToString(CultureInfo.InvariantCulture), Pair("2", "2%"), Pair("5", "5%"), Pair("10", "10%"), Pair("25", "25%")),
                        Toggle_("rememberzoomsession", "Remember zoom until closed", "Keep your zoom level across videos until Blend closes"),
                        Segments("osdseconds", "OSD timer", 52, () => OsdKey(st.OsdSeconds), Pair("1", "1s"), Pair("1.5", "1.5s"), Pair("2", "2s"), Pair("3", "3s"), Pair("5", "5s")));
                    yield return Card("Seek bar",
                        Toggle_("chapterticks", "Chapter marks"),
                        Toggle_("seekpreview", "Seekbar hover previews", "Shows a thumbnail while hovering the seek bar"));
                    yield return Card("Auto-skip chapters",
                        Toggle_("autoskipintro", "Auto-skip intro", "Skips opening chapters in any show from chapter names and lengths, with Undo"),
                        Toggle_("autoskipoutro", "Auto-skip outro", "Skips ending chapters in any show, with Undo"),
                        Slide("introskip", "Skip length without chapters", () => st.SkipSeconds + "s"));
                    yield return Card("Languages",
                        Segments("watch", "Viewing mode", 78, () => TrackPicker.ModeName(st.Watch), Pair("sub", "Sub"), Pair("dub", "Dub"), Pair("custom", "Custom")),
                        Pick("audiolang", st.Watch == WatchMode.Custom ? "Audio language" : "Dub language", () => Languages.Name(st.AudioLang)),
                        Pick("sublang", "Subtitle language", () => Languages.Name(st.SubLang)),
                        Note(WatchNote),
                        Note(() => st.Watch == WatchMode.Custom ? "Applies right away. A track you pick in the player stays for that video."
                            : "Auto means English here. A track you pick in the player stays for that video."));
                    break;

                case "video":
                    yield return Card("Video",
                        Segments("anime4k", "Anime4K preset", 84, () => Anime4K.Name(st.Anime4K), Anime4K.All.Select(m => Pair(Anime4K.Name(m), Anime4K.Label(m))).ToArray()),
                        Toggle_("showanime4konbar", "Show Anime4K button on player bar", "Quick toggle on the bottom dock"),
                        Toggle_("blackbars", "Remove black bars", "Applies to every video"),
                        Toggle_("smoothmotion", "Smooth motion", "Blends frames to match your screen"),
                        Note(() => "Works best while Blend is focused (Windows may throttle background windows)."));
                    yield return Card("Picture & Color",
                        PictureSlider("brightness", "Brightness"),
                        PictureSlider("contrast", "Contrast"),
                        PictureSlider("saturation", "Saturation"),
                        PictureSlider("gamma", "Gamma / Tone"),
                        PictureSlider("hue", "Hue"),
                        Note(() => "Changes show on the video as you drag, for every video. Double-click a slider to put it back to 0."),
                        Buttons(new Button_ { Key = "picturereset", Text = "Reset to default", Enabled = () => !PictureAdjust.IsDefault(st) }));
                    var audioCard = Card("Audio enhancement",
                        SegmentsHint("dialogueboost", "Dialogue boost", "Lifts voices and speech clarity without harshness", 62,
                            () => AudioFx.DialogueKey(st.DialogueBoost),
                            AudioFx.AllDialogue.Select(l => Pair(AudioFx.DialogueKey(l), AudioFx.DialogueLabel(l))).ToArray()),
                        Toggle_("nightmode", "Night mode", "Evens out quiet whispers and loud explosions"),
                        Segments("eqpreset", "Equalizer", 58, () => AudioFx.PresetKey(st.EqPreset),
                            AudioFx.AllPresets.Select(p => Pair(AudioFx.PresetKey(p), AudioFx.PresetLabel(p))).ToArray()));
                    for (int i = 0; i < AudioFx.BandCount; i++)
                    {
                        int idx = i;
                        audioCard.Rows.Add(Slide("eq:" + idx.ToString(CultureInfo.InvariantCulture), AudioFx.BandLabels[idx], () => AudioFx.FormatDb(st.EqBands[idx])));
                    }
                    audioCard.Rows.Add(Segments("audiochannels", "Channels", 74, () => AudioFx.OutputKey(st.AudioChannels),
                        AudioFx.AllOutputs.Select(o => Pair(AudioFx.OutputKey(o), AudioFx.OutputLabel(o))).ToArray()));
                    audioCard.Rows.Add(Slide("audiobalance", "Balance", () => AudioFx.FormatBalance(st.AudioBalance)));
                    audioCard.Rows.Add(Note(() => "Changes apply live with zero restart. Double-click any slider to reset it to 0."));
                    audioCard.Rows.Add(Buttons(new Button_ { Key = "audioreset", Text = "Reset audio", Enabled = () => !AudioFx.IsDefault(st) }));
                    yield return audioCard;
                    yield return Card("Subtitles",
                        Pick("subfont", "Font", () => Subtitles.FontText(st.Subs.Font)),
                        Slide("subsize", "Size", () => st.Subs.Size.ToString()),
                        Slide("subpos", "Vertical position", () => Subtitles.PositionText(st.Subs.Position)),
                        new Row { Kind = RowKind.Swatches, Key = "subcolor", Label = "Text colour", Colors = Subtitles.TextColors, Picked = () => Theme.TryHex(st.Subs.Color, out var c) ? c : Color.White },
                        Slide("suboutline", "Outline", () => Subtitles.EdgeText(st.Subs.Outline)),
                        Slide("subshadow", "Shadow", () => Subtitles.EdgeText(st.Subs.Shadow)),
                        Toggle_("subbox", "Background box"),
                        Toggle_("forceass", "Force style on .ASS", "Off keeps styled subtitles and signs exactly as they were made"),
                        Toggle_("autosyncsubs", "Auto-sync subtitles", "Lines subtitles up with speech when a video opens, with Undo"),
                        Toggle_("autoloadstreamsubs", "Auto-load online subtitles on streams", "Fetch matching subtitles automatically when a stream has none in your preferred language"),
                        Buttons(Btn("subreset", "Reset style")));
                    yield return Card("Online subtitles",
                        Note(() => "OpenSubtitles works out of the box with no API key. Add free personal keys below to also browse SubSource or SubDL."),
                        MaskedInput("subsourceapikey", "SubSource API key", () => st.SubSourceApiKey, v => { st.SubSourceApiKey = (v ?? "").Trim(); Applied(); },
                            "Free personal key from subsource.net (saved locally, never shared)."),
                        MaskedInput("subdlapikey", "SubDL API key", () => st.SubDlApiKey, v => { st.SubDlApiKey = (v ?? "").Trim(); Applied(); },
                            "Free personal key from subdl.com (saved locally, never shared)."));
                    break;

                case "discord":
                    yield return Card("Discord status",
                        Toggle_("discordrpc", "Show what I'm watching on Discord",
                            DiscordConfigured ? "Shows the title and episode on Discord (never your file path)" : "Needs setup"),
                        Toggle_("discordposter", "Poster art", "Sends the title to AniList to show cover art on Discord", () => !st.DiscordRpc || !DiscordConfigured),
                        Toggle_("discordeptitle", "Episode title", "Looks up the episode title on MyAnimeList by episode number", () => !st.DiscordRpc || !DiscordConfigured),
                        Segments("discordlink", "Profile link", 78, () => DiscordLinkShown, Pair("mal", "MAL"), Pair("anilist", "AniList"), Pair("none", "None")),
                        Note(() => "Buttons: Get Minibar, plus the profile link above. Other people see them on your profile; your own Discord never shows them.", "discordbuttonsnote"));
                    break;

                case "anime":
                    foreach (var g in AnimeGroups()) yield return g;
                    break;

                case "streaming":
                    var streamCard = Card("Torrent streaming",
                        Toggle_("streaming", "Enable torrent streaming (Experimental)",
                            "Streams .torrent files and magnet links locally in RAM with no leftover files. Direct P2P shares your IP with peers."),
                        Pick("streamcache", "RAM cache size", () => Settings.FormatStreamCache(st.StreamCacheMb),
                            "Held in RAM while streaming and freed immediately when you close the video."),
                        Folder("streamdownloaddir", "Downloads folder", () => st.EffectiveStreamDownloadDir,
                            "Where Stream & download and Download save video files."),
                        Note(() => IsTorrReady()
                            ? "Streaming engine: Ready (downloaded in Blend's tools folder; runs locally in RAM only when streaming)."
                            : "Streaming engine: Not downloaded (downloaded automatically on first use when streaming is enabled).", "streamstatus"),
                        Buttons(new Button_ { Key = "streaming:remove", Text = "Remove engine", Enabled = IsTorrReady }));
                    streamCard.Badge = () => IsTorrReady() ? "Ready" : "Not downloaded";
                    streamCard.BadgeActive = IsTorrReady;
                    yield return streamCard;

                    var dnsCard = Card("Encrypted DNS",
                        Toggle_("doh", "Built-in Encrypted DNS (DoH)",
                            "Looks sites up over HTTPS so you never need to change Windows DNS settings. Used by Blend's web requests and the Sources browser."),
                        Segments("dohprovider", "Provider", 92, () => DohProviders.Normalize(st.DohProvider),
                            Pair("cloudflare", "Cloudflare"), Pair("google", "Google"), Pair("quad9", "Quad9"), Pair("system", "System")),
                        Note(() => !st.DohEnabled || DohProviders.Normalize(st.DohProvider) == "system"
                            ? "Windows' own DNS is used."
                            : DohProviders.Normalize(st.DohProvider) == "quad9"
                                ? "Quad9 only answers over HTTP/2, which Blend's own requests can't use, so they use Windows DNS. The Sources browser does use Quad9, from the next time it opens a page."
                                : "Names are looked up through " + DohProviders.Label(st.DohProvider) + ". Anything that can't be found this way falls back to Windows DNS. The Sources browser picks the change up the next time it opens a page."));
                    dnsCard.Badge = () => st.DohEnabled && DohProviders.Normalize(st.DohProvider) != "system" ? DohProviders.Label(st.DohProvider) : "Off";
                    dnsCard.BadgeActive = () => st.DohEnabled && DohProviders.Normalize(st.DohProvider) != "system";
                    yield return dnsCard;

                    var libCard = Card("Linked library folders",
                        Toggle_("folderposters", "Posters on anime folders",
                            "Shows cover art on the folders in Downloads, including OneDrive and Google Drive ones. Sends each folder's name (never its path) to AniList."),
                        Note(() => "Link extra folders (such as OneDrive or another drive) to browse them alongside your Downloads folder. New downloads still save to Downloads folder.", "libfolders:note"),
                        Buttons(Btn("libfolders:add", "Add folder", true)));
                    if (st.LibraryFolders != null && st.LibraryFolders.Count > 0)
                    {
                        for (int i = 0; i < st.LibraryFolders.Count; i++)
                        {
                            int idx = i;
                            string folderPath = st.LibraryFolders[idx];
                            libCard.Rows.Add(Note(() => folderPath, "libfolders:item:" + idx.ToString(CultureInfo.InvariantCulture), true));
                            libCard.Rows.Add(Buttons(Btn("libfolders:remove:" + idx.ToString(CultureInfo.InvariantCulture), "Remove")));
                        }
                    }
                    else
                    {
                        libCard.Rows.Add(Note(() => "No extra folders linked yet.", "libfolders:empty"));
                    }
                    yield return libCard;

                    var rssCard = Card("RSS feeds",
                        Input("rss:name", "Feed name", () => rssDraftName, v => { rssDraftName = (v ?? "").Trim(); },
                            "Optional label (defaults to the site host)."),
                        Input("rss:url", "Feed URL", () => rssDraftUrl, v => { rssDraftUrl = (v ?? "").Trim(); },
                            "Paste an RSS feed URL using {query} for the search term."));
                    if (rssEditIndex >= 0)
                        rssCard.Rows.Add(Buttons(Btn("rss:save", "Save changes", true), Btn("rss:cancel", "Cancel")));
                    else
                        rssCard.Rows.Add(Buttons(Btn("rss:save", "Add feed", true)));
                    if (!string.IsNullOrWhiteSpace(rssStatus))
                        rssCard.Rows.Add(Note(() => rssStatus, "rss:status"));
                    if (st.RssFeeds != null && st.RssFeeds.Count > 0)
                    {
                        for (int i = 0; i < st.RssFeeds.Count; i++)
                        {
                            int idx = i;
                            var feed = st.RssFeeds[idx];
                            string title = string.IsNullOrWhiteSpace(feed.Name) ? RssFeedSource.DefaultNameForUrl(feed.Url) : feed.Name;
                            string hintUrl = feed.Url ?? "";
                            if (hintUrl.Length > 72) hintUrl = hintUrl.Substring(0, 69) + "...";
                            rssCard.Rows.Add(Toggle_("rss:toggle:" + idx.ToString(CultureInfo.InvariantCulture), title, hintUrl));
                            rssCard.Rows.Add(Buttons(
                                Btn("rss:edit:" + idx.ToString(CultureInfo.InvariantCulture), "Edit"),
                                Btn("rss:remove:" + idx.ToString(CultureInfo.InvariantCulture), "Remove")));
                        }
                    }
                    else
                    {
                        rssCard.Rows.Add(Note(() => "No RSS feeds added yet. Add one here or in the RSS tab of Open stream.", "rss:empty"));
                    }
                    yield return rssCard;

                    var debridCard = Card("Debrid",
                        Segments("debridprovider", "Provider", 94, () => st.DebridProvider, Pair("none", "None"), Pair("torbox", "TorBox"), Pair("realdebrid", "Real-Debrid")),
                        MaskedInput("debridapikey", "API key", () => st.DebridApiKey, v => { st.DebridApiKey = (v ?? "").Trim(); debridStatus = null; Applied(); },
                            "Saved locally. Resolves torrents to direct HTTPS playback without P2P."),
                        Buttons(new Button_
                        {
                            Key = "debrid:test",
                            Text = debridTesting ? "Testing..." : "Test",
                            Primary = true,
                            Enabled = () => !debridTesting && st.DebridProvider != "none" && !string.IsNullOrWhiteSpace(st.DebridApiKey),
                        }));
                    if (!string.IsNullOrWhiteSpace(debridStatus))
                        debridCard.Rows.Add(Note(() => debridStatus, "debrid:status"));
                    if (st.HasDebrid)
                    {
                        debridCard.Badge = () => DebridClient.ProviderDisplayName(st.DebridProvider);
                        debridCard.BadgeActive = () => true;
                    }
                    yield return debridCard;

                    yield return Card("Extra trackers",
                        MultilineInput("streamtrackers", "Extra trackers", () => st.StreamTrackers, v =>
                        {
                            st.StreamTrackers = Settings.FormatExtraTrackersMultiline(v);
                            NyaaClient.ExtraTrackers = st.StreamTrackers;
                            Applied();
                        }, "One udp:// or http(s):// tracker URL per line. Appended to P2P magnets."));

                    var addonsCard = Card("Movies & Series",
                        Toggle_("hideanimeinmovies", "Hide anime in Movies & Series", "Keep anime out of Movies & Series search results"),
                        Input("stremio:url", "Addon manifest URL", () => stremioDraftUrl, v => { stremioDraftUrl = (v ?? "").Trim(); },
                            "Paste https://.../manifest.json or stremio://... (P2P and Debrid)."),
                        Buttons(new Button_ { Key = "stremio:add", Text = stremioBusy ? "Checking..." : "Add addon", Primary = true, Enabled = () => !stremioBusy }));
                    if (!string.IsNullOrWhiteSpace(stremioStatus))
                        addonsCard.Rows.Add(Note(() => stremioStatus, "stremio:status"));
                    if (st.StremioAddons != null && st.StremioAddons.Count > 0)
                    {
                        for (int i = 0; i < st.StremioAddons.Count; i++)
                        {
                            int idx = i;
                            string label = StremioClient.ShortAddonLabel(st.StremioAddons[idx]);
                            addonsCard.Rows.Add(Note(() => label, null, true));
                            addonsCard.Rows.Add(Buttons(Btn("stremio:remove:" + idx.ToString(CultureInfo.InvariantCulture), "Remove")));
                        }
                    }
                    else
                    {
                        addonsCard.Rows.Add(Note(() => "No addons added yet. Add one here or in the Movies & Series tab of Open stream.", "stremio:empty"));
                    }
                    yield return addonsCard;
                    break;

                case "shortcuts":
                    bool firstCat = true;
                    foreach (var cat in ShortcutMap.Categories)
                    {
                        var items = ShortcutMap.InCategory(cat).ToList();
                        if (items.Count == 0) continue;
                        var card = Card(ShortcutMap.CategoryLabel(cat));
                        if (firstCat)
                        {
                            card.Rows.Add(Note(() => "Click a shortcut, then press the new keys. Esc cancels, Backspace or Delete clears to Unassigned. They work while Blend is focused, and Esc always leaves fullscreen."));
                            firstCat = false;
                        }
                        else if (cat == ShortcutCategory.Editor)
                        {
                            card.Rows.Add(Note(() => "These work while the editor is open. Esc closes the crop frame, then the editor, and Backspace deletes a part too."));
                        }
                        foreach (var a in items)
                            card.Rows.Add(new Row { Kind = RowKind.Shortcut, Key = a.Id, Label = ShortcutMap.LabelFor(a.Id, st.SeekShort, st.SeekLong, st.ZoomStep) });
                        if (cat == ShortcutCategory.Editor)
                            card.Rows.Add(Buttons(Btn("keysreset", "Reset all to defaults")));
                        yield return card;
                    }
                    break;

                default:
                    yield return Card("Look",
                        Segments("theme", "Theme", 78, () => Theme.ModeName(Theme.Mode), Pair("dark", "Dark"), Pair("oled", "OLED")),
                        new Row { Kind = RowKind.Accents, Key = "accent", Colors = Theme.Presets, Picked = () => Theme.Accent },
                        Toggle_("smoothui", "Smooth UI", "Smooth animations and scrolling. Turn off for lower CPU use."));
                    yield return Card("Home screen",
                        Toggle_("showrecent", "Show recently played", "Shows recently played videos on the empty home screen (Spacebar resume still works)"),
                        Toggle_("showrecentthumbs", "Recently played thumbnails", "Off shows a compact file-names-only strip", () => !st.ShowRecentlyPlayed));
                    yield return Card("Windows",
                        Toggle_("newwindow", "Open each video in its own window", "Off reuses the open window"),
                        Toggle_("lockshape", "Lock window to video shape", "Keeps the window at the video's shape when resizing; hold Shift to resize freely"),
                        Toggle_("pinstay", "Keep window in place when pinning", "Stay at the current position instead of jumping to the last pinned spot"),
                        Toggle_("taskbarbuttons", "Taskbar preview buttons", "Previous, Play/Pause and Next under Blend's taskbar preview"),
                        Toggle_("taskbarprogress", "Show playback progress on taskbar", "Shows video progress and paused state on the taskbar icon"));
                    yield return Card("Screen share",
                        Toggle_("screensharebar", "Show progress bar in screen share", "Keeps the playback bar visible when sharing Blend's window"));
                    yield return Card("Player bar",
                        Toggle_("showskip", "Skip intro", "Off: the keyboard shortcut and the More menu still skip"),
                        Toggle_("showanime4k", "Anime4K pill"),
                        Toggle_("showcompare", "Hold to compare"),
                        Toggle_("showbars", "Remove black bars"),
                        Toggle_("showedit", "Edit video", "The film button beside Settings at the top; it opens and closes the editor"),
                        Toggle_("showqueue", "Up next queue"),
                        Toggle_("showcopy", "Copy frame"),
                        Toggle_("showspeed", "Speed"),
                        Slide("hidedelay", "Hide the bars after the mouse rests", () => Seconds(st.HideDelay)));
                    yield return Card("Saved originals",
                        Toggle_("keeporiginalonsave", "Keep original when saving edits", "Lets you revert or re-edit saved videos later"),
                        Segments("originalsvaultmaxgb", "Storage limit", 76, () => st.OriginalsVaultMaxGb.ToString(CultureInfo.InvariantCulture),
                            Pair("5", "5 GB"), Pair("10", "10 GB"), Pair("25", "25 GB"), Pair("0", "Unlimited")),
                        Note(() => originalsStatusText, "originals:status"),
                        Buttons(new Button_ { Key = "originals:clear", Text = originalsClearing ? "Clearing..." : "Clear originals", Enabled = () => !originalsClearing && originalsVideoCount > 0 }));
                    bool on = isRegistered();
                    var player = Card("File associations & menus",
                        Note(() => note ?? "Blend lists itself in Open with and in Default apps for mkv, mp4, webm and other video files. Only for your account, and Unregister undoes it.", "playernote"),
                        on ? Buttons(Btn("defaults", "Open Default apps"), Btn("unregister", "Unregister")) : Buttons(Btn("register", "Register as video player", true)),
                        Toggle_("foldermenu", "Add to the folder right-click menu", "\"Identify and rename episodes with Blend\" (Show more options on Windows 11)"));
                    player.Badge = () => isRegistered() ? "Registered" : "Not registered";
                    yield return player;
                    yield return BuildUpdatesCard();
                    break;
            }
        }

        Group BuildUpdatesCard()
        {
            string statusText()
            {
                string ver = "Blend " + DisplayVersion;
                switch (updateState)
                {
                    case UpdateState.Checking: return ver + " · Checking for updates...";
                    case UpdateState.UpToDate: return ver + " · Up to date";
                    case UpdateState.Available: return ver + " · Update available: " + (availableRelease?.VersionText ?? "");
                    case UpdateState.Downloading:
                        return "Downloading Blend " + (availableRelease?.VersionText ?? "") +
                               (updateProgress > 0 ? " (" + updateProgress.ToString(CultureInfo.InvariantCulture) + "%)" : "...");
                    case UpdateState.Error: return ver + " · " + (updateError ?? "Could not check for updates");
                    default: return ver;
                }
            }

            Button_[] actionButtons()
            {
                switch (updateState)
                {
                    case UpdateState.Checking:
                        return new[] { new Button_ { Key = "update:check", Text = "Checking...", Enabled = () => false } };
                    case UpdateState.Available:
                        return new[]
                        {
                            new Button_ { Key = "update:download", Text = "Download & update", Primary = true, Enabled = () => !string.IsNullOrEmpty(availableRelease?.ZipUrl) },
                            Btn("update:whatsnew", "What's new"),
                            Btn("update:notes", "Release notes"),
                        };
                    case UpdateState.Downloading:
                        string dlLabel = updateProgress > 0
                            ? "Downloading " + updateProgress.ToString(CultureInfo.InvariantCulture) + "%..."
                            : "Downloading...";
                        return new[]
                        {
                            new Button_ { Key = "update:download", Text = dlLabel, Primary = true, Enabled = () => false },
                            Btn("update:notes", "Release notes"),
                        };
                    case UpdateState.Error:
                        return new[] { Btn("update:check", "Retry") };
                    default:
                        return new[] { Btn("update:check", "Check for updates") };
                }
            }

            var card = Card("Updates",
                Note(statusText, "update:status"),
                Toggle_("autocheckupdates", "Auto-check for updates", "Looks once a day when Blend starts"),
                Buttons(actionButtons()));
            if (updateState == UpdateState.Available && availableRelease != null)
            {
                card.Badge = () => "Update available";
                card.BadgeActive = () => true;
            }
            return card;
        }

        // Lightweight in-memory synonyms for live Settings search
        static readonly Dictionary<string, string> SearchKeywords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["theme"] = "theme dark oled light appearance look colour color",
            ["smoothui"] = "smooth ui animations motion performance cpu lag",
            ["showrecent"] = "recent recently played thumbnails empty home strip resume history",
            ["showrecentthumbs"] = "recent recently played thumbnails empty home compact names strip",
            ["accent"] = "accent color colour theme custom picker",
            ["newwindow"] = "window new instance separate",
            ["lockshape"] = "window shape aspect ratio lock resize",
            ["pinstay"] = "pin top mini position place stay window",
            ["taskbarbuttons"] = "taskbar preview buttons thumbnail media controls",
            ["taskbarprogress"] = "taskbar progress bar paused icon status",
            ["screensharebar"] = "share screen screenshare stream obs discord progress bar playback",
            ["foldermenu"] = "folder context right-click menu shell explorer rename",
            ["register"] = "file association default apps open with video player mkv mp4",
            ["unregister"] = "file association default apps open with video player",
            ["defaults"] = "file association default apps open with",
            ["resume"] = "resume playback continue remember position start",
            ["hold2x"] = "speed 2x fast forward hold mouse",
            ["scrollstep"] = "volume wheel scroll step audio",
            ["seekshort"] = "seek skip jump short arrow left right",
            ["seeklong"] = "seek skip jump long shift j",
            ["zoomstep"] = "zoom magnify scale step percent",
            ["rememberzoomsession"] = "zoom remember memory session keep reset",
            ["osdseconds"] = "osd toast notification overlay popup timer duration seconds message",
            ["chapterticks"] = "chapter ticks marks seek bar",
            ["seekpreview"] = "seekbar hover preview thumbnail scrub",
            ["autoskipintro"] = "skip intro opening op chapter auto",
            ["autoskipoutro"] = "skip outro ending ed chapter auto",
            ["introskip"] = "skip intro length seconds chapter",
            ["watch"] = "sub dub subtitle audio language viewing mode",
            ["audiolang"] = "audio dub language track sound",
            ["sublang"] = "sub subs subtitle language track",
            ["anime4k"] = "anime4k upscale shader sharpness video quality",
            ["showanime4konbar"] = "anime4k upscale bar dock button shader",
            ["blackbars"] = "black bars letterbox pillarbox crop video",
            ["smoothmotion"] = "smooth motion interpolation fps 60fps video",
            ["brightness"] = "color colour picture video image brightness",
            ["contrast"] = "color colour picture video image contrast",
            ["saturation"] = "color colour picture video image saturation",
            ["gamma"] = "color colour picture video image gamma tone",
            ["hue"] = "color colour picture video image hue",
            ["picturereset"] = "color colour picture reset default",
            ["dialogueboost"] = "audio dialogue voice speech boost clarity quiet loud sound sync",
            ["nightmode"] = "audio night mode loudness normalize normalizer dynaudnorm whisper explosion quiet loud",
            ["eqpreset"] = "audio eq equalizer preset flat dialogue night bass cinema custom sound",
            ["eq:0"] = "audio eq equalizer 60 hz sub bass low",
            ["eq:1"] = "audio eq equalizer 230 hz bass warmth low mid",
            ["eq:2"] = "audio eq equalizer 910 hz mid voice dialogue",
            ["eq:3"] = "audio eq equalizer 3.6 khz vocal presence clarity dialogue",
            ["eq:4"] = "audio eq equalizer 7.5 khz treble detail air",
            ["eq:5"] = "audio eq equalizer 14 khz treble sparkle high",
            ["audiochannels"] = "audio output channels auto stereo mono downmix headphones",
            ["audiobalance"] = "audio balance left right center stereo pan",
            ["audioreset"] = "audio reset default eq equalizer balance night dialogue sync",
            ["subfont"] = "sub subs subtitle font text style",
            ["subsize"] = "sub subs subtitle size text style",
            ["subpos"] = "sub subs subtitle position vertical",
            ["subcolor"] = "sub subs subtitle color colour text",
            ["suboutline"] = "sub subs subtitle outline border",
            ["subshadow"] = "sub subs subtitle shadow",
            ["subbox"] = "sub subs subtitle background box",
            ["forceass"] = "sub subs subtitle ass ssa styled",
            ["autosyncsubs"] = "sub subs subtitle sync timing ffmpeg",
            ["autoloadstreamsubs"] = "stream streams streaming sub subs subtitle subtitles auto automatic online arabic english opensubtitles download",
            ["subreset"] = "sub subs subtitle reset style",
            ["subsourceapikey"] = "opensubtitles subsource subdl online subtitles arabic english download api key",
            ["subdlapikey"] = "opensubtitles subdl subsource online subtitles arabic english download api key",
            ["discordrpc"] = "discord rpc status rich presence watching activity",
            ["discordposter"] = "discord poster cover art anilist",
            ["discordeptitle"] = "discord episode title mal myanimelist",
            ["discordlink"] = "discord profile link button mal anilist",
            ["aniskip"] = "aniskip anime skip intro outro online lookup",
            ["folderposters"] = "poster posters cover art anime folders downloads library cloud google drive onedrive anilist",
            ["aniskipask"] = "aniskip anime ask unsure search popup",
            ["noaskreset"] = "aniskip anime reset folders",
            ["trackanilist"] = "anilist al tracker sync anime list",
            ["trackmal"] = "mal myanimelist tracker sync anime list",
            ["trackwhen"] = "tracker sync mal anilist list progress when",
            ["trackpercent"] = "tracker sync mal anilist percent",
            ["trackminutes"] = "tracker sync mal anilist minutes",
            ["trackwatching"] = "tracker sync mal anilist watching status",
            ["seasonfolders"] = "season folders airing watching list anilist mal myanimelist make create library anime",
            ["animetitle"] = "anime title language romaji english name japanese",
            ["renameformat"] = "rename episode bulk format anime",
            ["renamepad"] = "rename episode digits padding anime",
            ["renamefolder"] = "rename episode bulk folder undo anime",
            ["fm:add"] = "fix matches folder anime identify",
            ["streaming"] = "torrent stream streaming rss feed search magnet stremio p2p experimental movies series debrid addon",
            ["streamcache"] = "torrent stream streaming cache ram memory buffer stremio",
            ["streamdownloaddir"] = "download downloads save folder directory path stream streaming torrent library onedrive cloud",
            ["libfolders:add"] = "library linked onedrive cloud folder folders downloads extra drive add",
            ["libfolders:note"] = "library linked onedrive cloud folder folders downloads extra drive",
            ["libfolders:empty"] = "library linked onedrive cloud folder folders downloads extra drive",
            ["streaming:remove"] = "torrent stream streaming engine torrserver remove delete",
            ["rss:name"] = "torrent stream streaming rss feed name source search magnet",
            ["rss:url"] = "torrent stream streaming rss feed url source search magnet",
            ["rss:save"] = "torrent stream streaming rss feed add save source",
            ["doh"] = "dns over https doh encrypted dns privacy block blocked site cloudflare google quad9 windows dns",
            ["dohprovider"] = "dns over https doh provider cloudflare google quad9 system default",
            ["hideanimeinmovies"] ="hide anime movies series stremio search results filter debrid",
            ["debridprovider"] = "debrid torbox real-debrid realdebrid cache cached stream direct https",
            ["debridapikey"] = "debrid torbox real-debrid realdebrid api key token cache cached stream",
            ["debrid:test"] = "debrid torbox real-debrid realdebrid test connection cache cached stream",
            ["streamtrackers"] = "torrent stream streaming tracker trackers magnet announce peers udp http",
            ["stremio:url"] = "stremio addon movies series debrid manifest url stream streaming",
            ["stremio:add"] = "stremio addon movies series debrid add stream streaming",
            ["stremio:empty"] = "stremio addon movies series debrid",
            ["stremio:status"] = "stremio addon movies series debrid",
            ["update:check"] = "update updates version download latest upgrade release check",
            ["update:download"] = "update updates version download latest upgrade release",
            ["update:notes"] = "update updates version release notes changelog",
            ["update:whatsnew"] = "update updates version whats new what's release notes changelog",
            ["autocheckupdates"] = "auto automatic update updates whats new what's version check startup daily",
            ["update:status"] = "update updates version download latest upgrade check",
            ["keeporiginalonsave"] = "original originals revert undo backup vault save editor storage clear",
            ["originalsvaultmaxgb"] = "original originals revert undo backup vault save editor storage clear limit gb unlimited",
            ["originals:status"] = "original originals revert undo backup vault save editor storage clear",
            ["originals:clear"] = "original originals revert undo backup vault save editor storage clear delete",
        };

        public static bool SearchMatches(string query, string haystack)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            string hay = haystack ?? "";
            foreach (var token in query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if (hay.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        string RowSearchText(string sectionName, string cardTitle, Row r)
        {
            var parts = new List<string> { sectionName, cardTitle };
            if (!string.IsNullOrEmpty(r.Label)) parts.Add(r.Label);
            if (!string.IsNullOrEmpty(r.Hint)) parts.Add(r.Hint);
            if (!string.IsNullOrEmpty(r.Key) && SearchKeywords.TryGetValue(r.Key, out var kw)) parts.Add(kw);
            if (r.Kind == RowKind.Note && r.Value != null) parts.Add(r.Value());
            if (r.Kind == RowKind.Folder) { parts.Add("change open folder"); }
            if (r.Kind == RowKind.Shortcut)
            {
                parts.Add("shortcut key keybind hotkey");
                parts.Add(st.Shortcuts.DisplayText(r.Key));
                var act = ShortcutMap.Action(r.Key);
                if (act != null && !string.IsNullOrEmpty(act.Keywords)) parts.Add(act.Keywords);
            }
            if (r.Options != null) foreach (var o in r.Options) parts.Add(o.Value);
            if (r.Buttons != null)
            {
                foreach (var b in r.Buttons)
                {
                    parts.Add(b.Text);
                    if (SearchKeywords.TryGetValue(b.Key, out var bkw)) parts.Add(bkw);
                    if (b.Key.Contains("anilist")) parts.Add("anilist tracker sync");
                    if (b.Key.Contains("mal")) parts.Add("mal myanimelist tracker sync");
                }
            }
            return string.Join(" ", parts);
        }

        IEnumerable<Group> SearchGroups(string query)
        {
            foreach (var page in PageNames)
            {
                foreach (var group in Groups(page.Key))
                {
                    var matched = new List<Row>();
                    bool hasInteractive = group.Rows.Any(r => r.Kind != RowKind.Note);
                    foreach (var row in group.Rows)
                    {
                        if (row.Kind == RowKind.Note && hasInteractive) continue;
                        if (SearchMatches(query, RowSearchText(page.Value, group.Title, row)))
                            matched.Add(row);
                    }
                    if (matched.Count > 0)
                        yield return new Group { Title = group.Title, SectionLabel = page.Value, Rows = matched };
                }
            }
        }
    }
}
