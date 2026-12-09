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
        public bool PinStayInPlace = true;               // pinstay=0: jump to saved pinned spot instead of staying in place
        public bool ScreenShareProgressBar;              // screensharebar=1: dock the playback bar inside the window so screen share captures it
        public bool Hold2x = true;                       // hold2x=0: holding the video or a side button does nothing
        public WatchMode Watch = WatchMode.Custom;       // watch=sub | dub | custom
        public string AudioLang = "", SubLang = "";      // audiolang (the dub language) / sublang: mpv language lists, empty = auto
        public readonly SubtitleStyle Subs = new SubtitleStyle();   // subfont, subsize, subpos, subcolor, suboutline, subshadow, subbox, forceass

        public const double MinHideDelay = 0.5, MaxHideDelay = 10, OldHideDelay = 1;
        public static readonly double DefaultHideDelay = Math.Round(OldHideDelay / 1.38, 3);   // 0.725s: the bars leave 1.38x sooner
        public const int MinScrollStep = 1, MaxScrollStep = 25, MinSkipSeconds = 10, MaxSkipSeconds = 240;
        public const int MinSeekShort = 1, MaxSeekShort = 60, MinSeekLong = 5, MaxSeekLong = 300;
        public const double MinOsdSeconds = 0.5, MaxOsdSeconds = 10.0, DefaultOsdSeconds = 2.0;
        public static readonly double[] OsdPresets = { 1.0, 1.5, 2.0, 3.0, 5.0 };
        public double HideDelay = DefaultHideDelay;      // barhide: seconds the bars stay after the mouse rests (only written when picked)
        public double OsdSeconds = DefaultOsdSeconds;    // osdseconds: seconds on-screen OSD/toast messages stay visible
        public bool ShowSkip;                            // showskip=1: the Skip intro button on the bar (the shortcut is always there)
        public bool ShowAnime4K = true, ShowAnime4KOnBar, ShowCompare = true, ShowBarsButton = true, ShowEdit = true, ShowQueue = true, ShowCopy = true, ShowSpeed = true;
        public bool ShowRecentlyPlayed = true;           // showrecent=0: hide Recently played strip on EmptyView (Spacebar resume still works)
        public bool ShowRecentlyPlayedThumbs = true;     // showrecentthumbs=0: compact file-names-only strip on EmptyView
        public bool ChapterTicks = true;                 // chapterticks=0: a plain seek bar
        public bool SeekPreview = true;                  // seekpreview=0: hide seekbar thumbnail preview
        public bool NewWindow;                           // newwindow=1: open each video in its own Blend window
        public bool LockVideoShape = true;               // lockshape=0: allow free window resizing without locking to video aspect
        public int ScrollStep = 5;                       // scrollstep: volume per wheel notch over the video
        public int SeekShort = 5;                        // seekshort: Left / Right seek step in seconds
        public int SeekLong = 30;                        // seeklong: Shift+Left / Right, J and L seek step in seconds
        public int ZoomStep = 10;                        // zoomstep: 2 | 5 | 10 | 25 percent per zoom step
        public bool RememberZoomInSession = true;        // rememberzoomsession=0: reset zoom to 100% when switching videos
        public bool AutoSkipIntro, AutoSkipOutro;        // autoskipintro / autoskipoutro
        public bool AniSkip;                             // aniskip=1: look up intro/outro online when file has no chapters (off by default)
        public bool AniSkipAsk;                          // aniskipask=1: pop up a search when AniSkip can't tell which anime it is (off by default)
        public NameFormat RenameFormat = NameFormat.Dash; // renameformat=dash|sxe|dashsxe|ep|episode: the rename tool's default
        public int RenamePad = 2;                        // renamepad=2|3: episode number digits
        public string LastFolder = "";                   // lastfolder=path: where the folder picker opens next time
        public bool TaskbarButtons = true;               // taskbarbuttons=0: no Previous / Play / Next under the taskbar preview
        public bool ShowTaskbarProgress = true;          // taskbarprogress=0: no playback progress indicator on the taskbar icon
        public bool FolderMenu;                          // foldermenu=1: "Identify and rename episodes with Blend" on the folder right-click menu
        public bool DiscordEpisodeTitle;                 // discordeptitle=1: show episode title line (looked up on MyAnimeList via Jikan)
        public string DiscordLink = "none";              // discordlink=mal|anilist|none (default none: never look up titles online automatically)
        public bool DiscordPoster;                       // discordposter=1: the anime's AniList cover as the Discord picture (sends the title to AniList)
        public bool SourcesNewestFirst;                  // sourcesnewest=1: the Sources tab lists a show's episodes newest first (0: oldest first)
        public bool FolderPosters;                       // folderposters=1: cover art on the Downloads library's anime folders (sends the folder name, not the path, to AniList; off by default)
        public string AnimeTitle = "english";            // animetitle=english|romaji: which title Blend shows for an anime (never changes matching)
        public string SourceLang = "all";                // sourcelang=all|<language code>: the Sources tab's language filter
        public bool DohEnabled;                          // doh=1: built-in encrypted DNS (off by default: Windows' own DNS is used)
        public string DohProvider = "cloudflare";        // dohprovider=cloudflare|google|quad9|system
        public string TrackWhen = "percent";             // trackwhen=percent|outro|end|manual
        public int TrackPercent = 80;                    // trackpercent: 50..100
        public int TrackMinMinutes = 3;                  // trackminutes: minutes actually played before an episode counts
        public bool TrackWatching;                       // trackwatching=1: mark "Watching" when an episode starts
        public bool TrackAniList = true, TrackMal = true; // trackanilist / trackmal: per-site on/off (only once connected)
        public string AniListClientId = "", MalClientId = "";   // anilistclientid / malclientid: the user's own app registrations
        public bool DiscordRpc;                          // discordrpc=1: show what's playing on local Discord app (off by default)
        public string DiscordClientId = "";              // discordclientid: optional Discord Application ID
        public bool AutoSyncSubs;                         // autosyncsubs: line subtitles up with the speech on open
        public bool AutoLoadStreamSubtitles;             // autoloadstreamsubs=1: fetch an online subtitle for a stream that has none in your language (off by default)
        public bool ResumePlayback = true;               // resume=0: always start videos from the beginning
        public bool SmoothMotion;                        // smoothmotion=1: mpv display-resample interpolation
        public DialogueBoostLevel DialogueBoost = DialogueBoostLevel.Off; // dialogueboost=off|light|medium|strong (legacy 1 -> medium)
        public bool NightMode;                           // nightmode=1: dynaudnorm late-night loudness normalizer
        public AudioEqPreset EqPreset = AudioEqPreset.Flat; // eqpreset=flat|dialogue|night|bass|cinema|custom
        public double[] EqBands = new double[AudioFx.BandCount]; // eqbands=6 comma-separated dB values (-12..+12)
        public AudioOutputMode AudioChannels = AudioOutputMode.Auto; // audiochannels=auto|stereo|mono
        public int AudioBalance;                         // audiobalance=-100..+100 (0 = center)
        public int Brightness, Contrast, Saturation, Gamma, Hue;   // brightness / contrast / saturation / gamma / hue: -100 to 100, 0 = as made
        public int SkipSeconds = 85;                     // introskip: how far to jump in a video without chapters
        public bool AutoPlayNext = true;                 // autoplaynext=0: stop after a video ends instead of advancing Up Next
        public QueueOrder QueueOrder = QueueOrder.Auto;  // queueorder=auto|name-asc|name-desc|created-asc|created-desc|modified-asc|modified-desc
        public bool SmoothUi = true;                     // smoothui=0: no animations or momentum scrolling (weak CPUs)
        public bool AutoCheckUpdates;                    // autocheckupdates=1: look for a new release at startup (off by default)
        public DateTime LastUpdateCheckUtc;              // lastupdatecheck: when that automatic look last ran
        public bool QueueShuffle;                        // queueshuffle=1: play Up Next in random order
        public RepeatMode QueueRepeat = RepeatMode.Off;  // queuerepeat=off|all|one
        public bool SnapKeyframes = true;                // snapkeyframes=0: free trim without snapping to keyframes
        public bool KeepOriginalOnSave;                  // keeporiginalonsave=1: keep uncut original in vault when saving edits
        public int OriginalsVaultMaxGb = 10;             // originalsvaultmaxgb=5|10|25|0 (0 = Unlimited)
        public static int ClampOriginalsVaultMaxGb(int gb) => (gb == 5 || gb == 10 || gb == 25 || gb == 0) ? gb : 10;
        public bool ExportCopyFile;                      // exportcopy=1: copy finished export file to clipboard
        public string ExportFolder = "";                 // exportfolder: empty = next to source video
        public int ExportTargetMb = 25;                  // exportmb: last picked target file size in MB
        public int ExportResCap = 0;                     // exportcap: 0 | 1080 | 720 | 480
        public string ExportEncoder = "auto";            // exportenc: auto | nvenc | qsv | amf | x264
        public int ClipSizeMb = ClipMath.DefaultPreset;  // clipsize=10|25|50|100|500|original: size limit for Copy clip
        public bool Streaming;                           // streaming=1: experimental torrent streaming (off by default)
        public string NyaaUrl = "";                      // nyaaurl: legacy single RSS search template (migrated into RssFeeds)
        public List<RssFeedSource> RssFeeds = new List<RssFeedSource>(); // rssfeeds: user-configured RSS feeds (blank by default)
        public string StreamTrackers = "";               // streamtrackers: user's extra magnet trackers (blank by default)
        public bool HideAnimeInMovies = true;            // hideanimeinmovies=0: allow anime in Movies & Series search
        public string DebridProvider = "none";           // debridprovider=none|torbox|realdebrid (opt-in, off by default)
        public string DebridApiKey = "";                 // debridapikey: personal Debrid API key (local only, never logged)
        public bool HasDebrid =>
            (string.Equals(DebridProvider, "torbox", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(DebridProvider, "realdebrid", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(DebridApiKey);

        public List<RssFeedSource> EffectiveRssFeeds()
        {
            var list = new List<RssFeedSource>();
            if (RssFeeds != null && RssFeeds.Count > 0)
            {
                foreach (var f in RssFeeds)
                {
                    if (f != null && f.Enabled && !string.IsNullOrWhiteSpace(f.Url))
                        list.Add(f);
                }
                return list;
            }
            string legacy = (NyaaUrl ?? "").Trim();
            if (legacy.Length > 0)
            {
                list.Add(new RssFeedSource
                {
                    Name = RssFeedSource.DefaultNameForUrl(legacy),
                    Url = legacy,
                    Enabled = true,
                });
            }
            return list;
        }

        public string EffectiveNyaaUrl
        {
            get
            {
                var feeds = EffectiveRssFeeds();
                return feeds.Count > 0 ? feeds[0].Url : "";
            }
        }
        public List<string> StremioAddons = new List<string>(); // stremioaddons=url1|url2 (normalized base URLs)
        public const int MinStreamCacheMb = 64, MaxStreamCacheMb = 5120, DefaultStreamCacheMb = 256;
        public static readonly int[] StreamCachePresets = { 64, 128, 256, 512, 1024, 2048, 5120 };
        public int StreamCacheMb = DefaultStreamCacheMb; // streamcache=64..5120 (MB): TorrServer RAM cache size
        public string StreamDownloadDir = "";            // streamdownloaddir: empty = %USERPROFILE%\Downloads\Blend
        public List<string> LibraryFolders = new List<string>(); // libraryfolders: extra linked folders shown in Downloads tab
        public static string DefaultStreamDownloadDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Blend");
        public string EffectiveStreamDownloadDir =>
            !string.IsNullOrWhiteSpace(StreamDownloadDir) ? StreamDownloadDir.Trim() : DefaultStreamDownloadDir;

        public static string NormalizeLibraryFolderPath(string raw)
        {
            string s = (raw ?? "").Trim().Trim('"').Trim();
            if (s.Length == 0) return "";
            if (s.Length > 3) s = s.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return s;
        }

        public static List<string> ParseLibraryFolders(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string decoded;
                try { decoded = Uri.UnescapeDataString(part.Trim()); }
                catch { decoded = part.Trim(); }
                string norm = NormalizeLibraryFolderPath(decoded);
                if (norm.Length > 0 && seen.Add(norm))
                    list.Add(norm);
            }
            return list;
        }

        public static string SerializeLibraryFolders(IEnumerable<string> folders)
        {
            if (folders == null) return "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<string>();
            foreach (var f in folders)
            {
                string norm = NormalizeLibraryFolderPath(f);
                if (norm.Length > 0 && seen.Add(norm))
                    clean.Add(Uri.EscapeDataString(norm));
            }
            return string.Join("|", clean);
        }

        public bool AddLibraryFolder(string path)
        {
            string norm = NormalizeLibraryFolderPath(path);
            if (norm.Length == 0) return false;
            if (string.Equals(norm, NormalizeLibraryFolderPath(EffectiveStreamDownloadDir), StringComparison.OrdinalIgnoreCase))
                return false;
            if (LibraryFolders == null) LibraryFolders = new List<string>();
            if (LibraryFolders.Any(x => string.Equals(NormalizeLibraryFolderPath(x), norm, StringComparison.OrdinalIgnoreCase)))
                return false;
            LibraryFolders.Add(norm);
            return true;
        }

        public bool RemoveLibraryFolder(string path)
        {
            if (LibraryFolders == null || LibraryFolders.Count == 0) return false;
            string norm = NormalizeLibraryFolderPath(path);
            int removed = LibraryFolders.RemoveAll(x => string.Equals(NormalizeLibraryFolderPath(x), norm, StringComparison.OrdinalIgnoreCase));
            return removed > 0;
        }

        public static int ClampStreamCacheMb(int mb) => Math.Max(MinStreamCacheMb, Math.Min(MaxStreamCacheMb, mb));

        public static string FormatStreamCache(int mb)
        {
            int c = ClampStreamCacheMb(mb);
            return c >= 1024 && c % 1024 == 0
                ? (c / 1024).ToString(CultureInfo.InvariantCulture) + " GB"
                : c.ToString(CultureInfo.InvariantCulture) + " MB";
        }
        public Rectangle StreamWindow = Rectangle.Empty; // streamwindow=x,y,w,h
        public string SubSourceApiKey = "";              // subsourceapikey: personal SubSource API key (local only)
        public string SubDlApiKey = "";                  // subdlapikey: personal SubDL API key (local only)
        public string OnlineSubProvider = "opensubtitles"; // onlinesubprovider=opensubtitles|subsource|subdl
        public string OnlineSubLang = "ar,en";           // onlinesublang=ar,en|ar|en|all
        public bool OnlineSubHideHi;                     // onlinesubhidehi=1
        public bool OnlineSubSaveBeside;                 // onlinesubsavebeside=1
        public Rectangle OnlineSubWindow = Rectangle.Empty; // onlinesubwindow=x,y,w,h
        public readonly ShortcutMap Shortcuts = new ShortcutMap();  // key.<action>=Shift+Left,J (only changed ones are written)

        public void Clamp()
        {
            HideDelay = double.IsNaN(HideDelay) ? DefaultHideDelay : Math.Max(MinHideDelay, Math.Min(MaxHideDelay, HideDelay));
            OsdSeconds = double.IsNaN(OsdSeconds) || double.IsInfinity(OsdSeconds) ? DefaultOsdSeconds : Math.Max(MinOsdSeconds, Math.Min(MaxOsdSeconds, Math.Round(OsdSeconds, 2)));
            ScrollStep = Math.Max(MinScrollStep, Math.Min(MaxScrollStep, ScrollStep));
            SeekShort = Math.Max(MinSeekShort, Math.Min(MaxSeekShort, SeekShort));
            SeekLong = Math.Max(MinSeekLong, Math.Min(MaxSeekLong, SeekLong));
            if (ZoomStep != 2 && ZoomStep != 5 && ZoomStep != 10 && ZoomStep != 25) ZoomStep = 10;
            SkipSeconds = Math.Max(MinSkipSeconds, Math.Min(MaxSkipSeconds, SkipSeconds));
            if (RenamePad != 3) RenamePad = 2;
            TrackPercent = Math.Max(50, Math.Min(100, TrackPercent));
            TrackMinMinutes = Math.Max(0, Math.Min(20, TrackMinMinutes));
            if (TrackWhen != "outro" && TrackWhen != "end" && TrackWhen != "manual") TrackWhen = "percent";
            foreach (var n in PictureAdjust.Names) PictureAdjust.Set(this, n, PictureAdjust.Get(this, n));
            EqBands = AudioFx.EnsureBands(EqBands);
            if (EqPreset != AudioEqPreset.Custom)
                EqBands = AudioFx.PresetBands(EqPreset);
            AudioBalance = AudioFx.ClampBalance(AudioBalance);
            ExportTargetMb = Math.Max(1, Math.Min(4096, ExportTargetMb));
            OriginalsVaultMaxGb = ClampOriginalsVaultMaxGb(OriginalsVaultMaxGb);
            if (ExportResCap != 0 && ExportResCap != 480 && ExportResCap != 720 && ExportResCap != 1080) ExportResCap = 0;
            if (!ClipMath.IsPreset(ClipSizeMb)) ClipSizeMb = ClipMath.DefaultPreset;
            StreamCacheMb = ClampStreamCacheMb(StreamCacheMb);
            string deb = (DebridProvider ?? "").Trim().ToLowerInvariant();
            DebridProvider = (deb == "torbox" || deb == "realdebrid") ? deb : "none";
            if (RssFeeds == null) RssFeeds = new List<RssFeedSource>();
            if (LibraryFolders == null) LibraryFolders = new List<string>();
            string prov = (OnlineSubProvider ?? "").Trim().ToLowerInvariant();
            OnlineSubProvider = (prov == "subdl" || prov == "subsource" || prov == "opensubtitles") ? prov : "opensubtitles";
            string lang = (OnlineSubLang ?? "").Trim().ToLowerInvariant();
            OnlineSubLang = (lang == "ar" || lang == "en" || lang == "all" || lang == "ar,en") ? lang : "ar,en";
            Subs.Clamp();
        }

        // a file we couldn't read stays untouched: never overwrite his settings with defaults
        public bool SaveBlocked { get; private set; }
        Dictionary<string, string> baseline;

        public static Settings Load() => Load(Paths.Settings);

        public static Settings Load(string path)
        {
            var s = new Settings();
            bool hasRssFeedsKey = false;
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
                        case "osdseconds": if (Number(v, out double osd)) s.OsdSeconds = osd; break;
                        case "showskip": s.ShowSkip = v == "1"; break;
                        case "showanime4k": s.ShowAnime4K = v != "0"; break;
                        case "showanime4konbar": s.ShowAnime4KOnBar = v == "1"; break;
                        case "showcompare": s.ShowCompare = v != "0"; break;
                        case "showbars": s.ShowBarsButton = v != "0"; break;
                        case "showedit": s.ShowEdit = v != "0"; break;
                        case "showqueue": s.ShowQueue = v != "0"; break;
                        case "showcopy": s.ShowCopy = v != "0"; break;
                        case "showspeed": s.ShowSpeed = v != "0"; break;
                        case "showrecent": s.ShowRecentlyPlayed = v != "0"; break;
                        case "showrecentthumbs": s.ShowRecentlyPlayedThumbs = v != "0"; break;
                        case "chapterticks": s.ChapterTicks = v != "0"; break;
                        case "seekpreview": s.SeekPreview = v != "0"; break;
                        case "newwindow": s.NewWindow = v == "1"; break;
                        case "lockshape": s.LockVideoShape = v != "0"; break;
                        case "scrollstep": if (int.TryParse(v, out int step)) s.ScrollStep = step; break;
                        case "seekshort": if (int.TryParse(v, out int sh)) s.SeekShort = sh; break;
                        case "seeklong": if (int.TryParse(v, out int lg)) s.SeekLong = lg; break;
                        case "zoomstep": if (int.TryParse(v, out int zs)) s.ZoomStep = zs; break;
                        case "rememberzoomsession": s.RememberZoomInSession = v != "0"; break;
                        case "autoskipintro": s.AutoSkipIntro = v == "1"; break;
                        case "autoskipoutro": s.AutoSkipOutro = v == "1"; break;
                        case "aniskip": s.AniSkip = v == "1"; break;
                        case "discordrpc": s.DiscordRpc = v == "1"; break;
                        case "aniskipask": s.AniSkipAsk = v == "1"; break;
                        case "renameformat": s.RenameFormat = EpisodeRename.Parse(v); break;
                        case "renamepad": if (int.TryParse(v, out int pad)) s.RenamePad = pad; break;
                        case "foldermenu": s.FolderMenu = v == "1"; break;
                        case "taskbarbuttons": s.TaskbarButtons = v != "0"; break;
                        case "taskbarprogress": s.ShowTaskbarProgress = v != "0"; break;
                        case "discordposter": s.DiscordPoster = v == "1"; break;
                        case "folderposters": s.FolderPosters = v == "1"; break;
                        case "sourcesnewest": s.SourcesNewestFirst = v == "1"; break;
                        case "animetitle": s.AnimeTitle = v.Equals("romaji", StringComparison.OrdinalIgnoreCase) ? "romaji" : "english"; break;
                        case "doh": s.DohEnabled = v == "1"; break;
                        case "dohprovider": s.DohProvider = DohProviders.Normalize(v.Trim().ToLowerInvariant()); break;
                        case "sourcelang": s.SourceLang = v.Trim().ToLowerInvariant() is string sl && System.Text.RegularExpressions.Regex.IsMatch(sl, "^[a-z]{2,3}$") ? sl : "all"; break;
                        case "discordeptitle": s.DiscordEpisodeTitle = v == "1"; break;
                        case "discordlink": s.DiscordLink = v == "mal" || v == "anilist" || v == "none" ? v : "none"; break;
                        case "trackwhen": s.TrackWhen = v.ToLowerInvariant(); break;
                        case "trackpercent": if (int.TryParse(v, out int tp)) s.TrackPercent = tp; break;
                        case "trackminutes": if (int.TryParse(v, out int tm)) s.TrackMinMinutes = tm; break;
                        case "trackwatching": s.TrackWatching = v == "1"; break;
                        case "trackanilist": s.TrackAniList = v != "0"; break;
                        case "trackmal": s.TrackMal = v != "0"; break;
                        case "anilistclientid": s.AniListClientId = v; break;
                        case "malclientid": s.MalClientId = v; break;
                        case "discordclientid": s.DiscordClientId = v; break;
                        case "autosyncsubs": s.AutoSyncSubs = v == "1"; break;
                        case "autoloadstreamsubs": s.AutoLoadStreamSubtitles = v == "1"; break;
                        case "resume": s.ResumePlayback = v != "0"; break;
                        case "smoothmotion": s.SmoothMotion = v == "1"; break;
                        case "dialogueboost": s.DialogueBoost = AudioFx.ParseDialogue(v); break;
                        case "nightmode": s.NightMode = v == "1"; break;
                        case "eqpreset": s.EqPreset = AudioFx.ParsePreset(v); break;
                        case "eqbands": s.EqBands = AudioFx.ParseBands(v); break;
                        case "audiochannels": s.AudioChannels = AudioFx.ParseOutput(v); break;
                        case "audiobalance": if (int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int bal)) s.AudioBalance = bal; break;
                        case "brightness":
                        case "contrast":
                        case "saturation":
                        case "gamma":
                        case "hue": if (int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int level)) PictureAdjust.Set(s, k, level); break;
                        case "introskip": if (int.TryParse(v, out int secs)) s.SkipSeconds = secs; break;
                        case "autoplaynext": s.AutoPlayNext = v != "0"; break;
                        case "smoothui": s.SmoothUi = v != "0"; break;
                        case "autocheckupdates": s.AutoCheckUpdates = v == "1"; break;
                        case "lastupdatecheck": if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var checkedAt)) s.LastUpdateCheckUtc = checkedAt.ToUniversalTime(); break;
                        case "queueorder": s.QueueOrder = QueueMeta.ParseOrder(v); break;
                        case "queueshuffle": s.QueueShuffle = v == "1"; break;
                        case "queuerepeat": s.QueueRepeat = QueueMeta.ParseRepeat(v); break;
                        case "snapkeyframes": s.SnapKeyframes = v != "0"; break;
                        case "keeporiginalonsave": s.KeepOriginalOnSave = v == "1"; break;
                        case "originalsvaultmaxgb": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ovg)) s.OriginalsVaultMaxGb = ovg; break;
                        case "exportcopy": s.ExportCopyFile = v == "1"; break;
                        case "exportfolder": s.ExportFolder = v; break;
                        case "lastfolder": s.LastFolder = v; break;
                        case "exportmb": if (int.TryParse(v, out int emb)) s.ExportTargetMb = emb; break;
                        case "exportcap": if (int.TryParse(v, out int cap)) s.ExportResCap = cap; break;
                        case "exportenc": s.ExportEncoder = v; break;
                        case "clipsize": s.ClipSizeMb = ClipMath.Parse(v); break;
                        case "streaming": s.Streaming = v == "1"; break;
                        case "nyaaurl": s.NyaaUrl = v; break;
                        case "rssfeeds": s.RssFeeds = ParseRssFeeds(v); hasRssFeedsKey = true; break;
                        case "streamtrackers": s.StreamTrackers = FormatExtraTrackersMultiline(v); break;
                        case "hideanimeinmovies": s.HideAnimeInMovies = v != "0"; break;
                        case "debridprovider": s.DebridProvider = v; break;
                        case "debridapikey": s.DebridApiKey = v; break;
                        case "stremioaddons": s.StremioAddons = ParseStremioAddons(v); break;
                        case "streamcache": if (int.TryParse(v, out int sc)) s.StreamCacheMb = sc; break;
                        case "streamdownloaddir": s.StreamDownloadDir = v; break;
                        case "libraryfolders": s.LibraryFolders = ParseLibraryFolders(v); break;
                        case "streamwindow": s.StreamWindow = Rect(v); break;
                        case "subsourceapikey": s.SubSourceApiKey = v; break;
                        case "subdlapikey": s.SubDlApiKey = v; break;
                        case "onlinesubprovider": s.OnlineSubProvider = v; break;
                        case "onlinesublang": s.OnlineSubLang = v; break;
                        case "onlinesubhidehi": s.OnlineSubHideHi = v == "1"; break;
                        case "onlinesubsavebeside": s.OnlineSubSaveBeside = v == "1"; break;
                        case "onlinesubwindow": s.OnlineSubWindow = Rect(v); break;
                        case "keepontop": s.KeepOnTop = v == "1"; break;
                        case "mini": s.Mini = v == "1"; break;
                        case "pinstay": s.PinStayInPlace = v != "0"; break;
                        case "screensharebar": s.ScreenShareProgressBar = v == "1"; break;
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
            if (!hasRssFeedsKey && s.RssFeeds.Count == 0 && !string.IsNullOrWhiteSpace(s.NyaaUrl))
            {
                string legacy = s.NyaaUrl.Trim();
                s.RssFeeds.Add(new RssFeedSource
                {
                    Name = RssFeedSource.DefaultNameForUrl(legacy),
                    Url = legacy,
                    Enabled = true,
                });
            }
            s.Clamp();
            s.baseline = s.ToMap();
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

        public static List<RssFeedSource> ParseRssFeeds(string raw)
        {
            var list = new List<RssFeedSource>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split(';');
                if (parts.Length < 3) continue;
                bool enabled = parts[0].Trim() != "0";
                string name, url;
                try
                {
                    name = Uri.UnescapeDataString(parts[1].Trim()).Trim();
                    url = Uri.UnescapeDataString(parts[2].Trim()).Trim();
                }
                catch { continue; }
                if (!RssFeedSource.IsValidUrl(url)) continue;
                if (!seen.Add(url)) continue;
                if (name.Length == 0) name = RssFeedSource.DefaultNameForUrl(url);
                list.Add(new RssFeedSource { Name = name, Url = url, Enabled = enabled });
            }
            return list;
        }

        public static string SerializeRssFeeds(IEnumerable<RssFeedSource> feeds)
        {
            if (feeds == null) return "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<string>();
            foreach (var f in feeds)
            {
                if (f == null) continue;
                string url = (f.Url ?? "").Trim();
                if (!RssFeedSource.IsValidUrl(url) || !seen.Add(url)) continue;
                string name = (f.Name ?? "").Trim();
                if (name.Length == 0) name = RssFeedSource.DefaultNameForUrl(url);
                clean.Add((f.Enabled ? "1" : "0") + ";" + Uri.EscapeDataString(name) + ";" + Uri.EscapeDataString(url));
            }
            return string.Join("|", clean);
        }

        public static string FormatExtraTrackersMultiline(string raw)
        {
            var list = NyaaClient.ParseExtraTrackers(raw);
            return list.Count == 0 ? "" : string.Join("\n", list);
        }

        public static string SerializeExtraTrackers(string raw)
        {
            var list = NyaaClient.ParseExtraTrackers(raw);
            return list.Count == 0 ? "" : string.Join("|", list);
        }

        public static List<string> ParseStremioAddons(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in raw.Split(new[] { '|', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string norm = StremioClient.NormalizeAddonBaseUrl(part);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                    list.Add(norm);
            }
            return list;
        }

        public static string SerializeStremioAddons(IEnumerable<string> addons)
        {
            if (addons == null) return "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<string>();
            foreach (var a in addons)
            {
                string norm = StremioClient.NormalizeAddonBaseUrl(a);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                    clean.Add(norm);
            }
            return string.Join("|", clean);
        }

        static readonly object saveGate = new object();

        Dictionary<string, string> ToMap()
        {
            Clamp();
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["theme"] = Theme,
                ["accent"] = Accent,
                ["volume"] = Math.Max(0, Math.Min(150, Volume)).ToString(CultureInfo.InvariantCulture),
                ["muted"] = Flag(Muted),
                ["anime4k"] = Blend.Anime4K.Name(Anime4K),
                ["blackbars"] = Flag(BlackBars),
                ["registered"] = Flag(RegisteredPlayer),
                ["autoregister"] = Flag(AutoRegister),
                ["keepontop"] = Flag(KeepOnTop),
                ["mini"] = Flag(Mini),
                ["pinstay"] = Flag(PinStayInPlace),
                ["screensharebar"] = Flag(ScreenShareProgressBar),
                ["hold2x"] = Flag(Hold2x),
                ["showskip"] = Flag(ShowSkip),
                ["showanime4k"] = Flag(ShowAnime4K),
                ["showanime4konbar"] = Flag(ShowAnime4KOnBar),
                ["showcompare"] = Flag(ShowCompare),
                ["showbars"] = Flag(ShowBarsButton),
                ["showedit"] = Flag(ShowEdit),
                ["showqueue"] = Flag(ShowQueue),
                ["showcopy"] = Flag(ShowCopy),
                ["showspeed"] = Flag(ShowSpeed),
                ["showrecent"] = Flag(ShowRecentlyPlayed),
                ["showrecentthumbs"] = Flag(ShowRecentlyPlayedThumbs),
                ["chapterticks"] = Flag(ChapterTicks),
                ["seekpreview"] = Flag(SeekPreview),
                ["newwindow"] = Flag(NewWindow),
                ["lockshape"] = Flag(LockVideoShape),
                ["scrollstep"] = ScrollStep.ToString(CultureInfo.InvariantCulture),
                ["seekshort"] = SeekShort.ToString(CultureInfo.InvariantCulture),
                ["seeklong"] = SeekLong.ToString(CultureInfo.InvariantCulture),
                ["zoomstep"] = ZoomStep.ToString(CultureInfo.InvariantCulture),
                ["rememberzoomsession"] = Flag(RememberZoomInSession),
                ["osdseconds"] = Number(OsdSeconds),
                ["autoskipintro"] = Flag(AutoSkipIntro),
                ["autoskipoutro"] = Flag(AutoSkipOutro),
                ["aniskip"] = Flag(AniSkip),
                ["discordrpc"] = Flag(DiscordRpc),
                ["aniskipask"] = Flag(AniSkipAsk),
                ["renameformat"] = EpisodeRename.Key(RenameFormat),
                ["renamepad"] = RenamePad.ToString(CultureInfo.InvariantCulture),
                ["foldermenu"] = Flag(FolderMenu),
                ["taskbarbuttons"] = Flag(TaskbarButtons),
                ["taskbarprogress"] = Flag(ShowTaskbarProgress),
                ["discordposter"] = Flag(DiscordPoster),
                ["folderposters"] = Flag(FolderPosters),
                ["sourcesnewest"] = Flag(SourcesNewestFirst),
                ["animetitle"] = AnimeTitle == "romaji" ? "romaji" : "english",
                ["sourcelang"] = string.IsNullOrWhiteSpace(SourceLang) ? "all" : SourceLang,
                ["doh"] = Flag(DohEnabled),
                ["dohprovider"] = DohProviders.Normalize(DohProvider),
                ["discordeptitle"] = Flag(DiscordEpisodeTitle),
                ["trackwhen"] = TrackWhen,
                ["trackpercent"] = TrackPercent.ToString(CultureInfo.InvariantCulture),
                ["trackminutes"] = TrackMinMinutes.ToString(CultureInfo.InvariantCulture),
                ["trackwatching"] = Flag(TrackWatching),
                ["trackanilist"] = Flag(TrackAniList),
                ["trackmal"] = Flag(TrackMal),
                ["autosyncsubs"] = Flag(AutoSyncSubs),
                ["autoloadstreamsubs"] = Flag(AutoLoadStreamSubtitles),
                ["resume"] = Flag(ResumePlayback),
                ["smoothmotion"] = Flag(SmoothMotion),
                ["dialogueboost"] = AudioFx.DialogueKey(DialogueBoost),
                ["nightmode"] = Flag(NightMode),
                ["eqpreset"] = AudioFx.PresetKey(EqPreset),
                ["eqbands"] = AudioFx.SerializeBands(EqBands),
                ["audiochannels"] = AudioFx.OutputKey(AudioChannels),
                ["audiobalance"] = AudioFx.ClampBalance(AudioBalance).ToString(CultureInfo.InvariantCulture),
                ["brightness"] = Brightness.ToString(CultureInfo.InvariantCulture),
                ["contrast"] = Contrast.ToString(CultureInfo.InvariantCulture),
                ["saturation"] = Saturation.ToString(CultureInfo.InvariantCulture),
                ["gamma"] = Gamma.ToString(CultureInfo.InvariantCulture),
                ["hue"] = Hue.ToString(CultureInfo.InvariantCulture),
                ["introskip"] = SkipSeconds.ToString(CultureInfo.InvariantCulture),
                ["autoplaynext"] = Flag(AutoPlayNext),
                ["queueorder"] = QueueMeta.OrderName(QueueOrder),
                ["queueshuffle"] = Flag(QueueShuffle),
                ["smoothui"] = Flag(SmoothUi),
                ["autocheckupdates"] = Flag(AutoCheckUpdates),
                ["queuerepeat"] = QueueMeta.RepeatName(QueueRepeat),
                ["snapkeyframes"] = Flag(SnapKeyframes),
                ["keeporiginalonsave"] = Flag(KeepOriginalOnSave),
                ["originalsvaultmaxgb"] = OriginalsVaultMaxGb.ToString(CultureInfo.InvariantCulture),
                ["exportcopy"] = Flag(ExportCopyFile),
                ["exportmb"] = ExportTargetMb.ToString(CultureInfo.InvariantCulture),
                ["exportcap"] = ExportResCap.ToString(CultureInfo.InvariantCulture),
                ["exportenc"] = ExportEncoder,
                ["clipsize"] = ClipMath.Stored(ClipSizeMb),
                ["streaming"] = Flag(Streaming),
                ["hideanimeinmovies"] = Flag(HideAnimeInMovies),
                ["debridprovider"] = DebridProvider,
                ["streamcache"] = StreamCacheMb.ToString(CultureInfo.InvariantCulture),
                ["onlinesubprovider"] = OnlineSubProvider,
                ["onlinesublang"] = OnlineSubLang,
                ["onlinesubhidehi"] = Flag(OnlineSubHideHi),
                ["onlinesubsavebeside"] = Flag(OnlineSubSaveBeside),
                ["watch"] = TrackPicker.ModeName(Watch),
                ["audiolang"] = AudioLang,
                ["sublang"] = SubLang,
                ["subfont"] = Subs.Font,
                ["subsize"] = Subs.Size.ToString(CultureInfo.InvariantCulture),
                ["subpos"] = Subs.Position.ToString(CultureInfo.InvariantCulture),
                ["subcolor"] = Subs.Color,
                ["suboutline"] = Number(Subs.Outline),
                ["subshadow"] = Number(Subs.Shadow),
                ["subbox"] = Flag(Subs.Box),
                ["forceass"] = Flag(Subs.ForceAss),
            };
            if (!Window.IsEmpty) m["window"] = Rect(Window);
            if (LastUpdateCheckUtc != default(DateTime)) m["lastupdatecheck"] = LastUpdateCheckUtc.ToString("o", CultureInfo.InvariantCulture);
            if (!MiniWindow.IsEmpty) m["miniwindow"] = Rect(MiniWindow);
            if (!StreamWindow.IsEmpty) m["streamwindow"] = Rect(StreamWindow);
            if (!OnlineSubWindow.IsEmpty) m["onlinesubwindow"] = Rect(OnlineSubWindow);
            if (!string.IsNullOrWhiteSpace(SubSourceApiKey)) m["subsourceapikey"] = SubSourceApiKey.Trim();
            if (!string.IsNullOrWhiteSpace(SubDlApiKey)) m["subdlapikey"] = SubDlApiKey.Trim();
            if (!string.IsNullOrWhiteSpace(NyaaUrl)) m["nyaaurl"] = NyaaUrl.Trim();
            string rssJoined = SerializeRssFeeds(RssFeeds);
            if (!string.IsNullOrEmpty(rssJoined)) m["rssfeeds"] = rssJoined;
            string trackersJoined = SerializeExtraTrackers(StreamTrackers);
            if (!string.IsNullOrEmpty(trackersJoined)) m["streamtrackers"] = trackersJoined;
            if (!string.IsNullOrWhiteSpace(DebridApiKey)) m["debridapikey"] = DebridApiKey.Trim();
            if (!string.IsNullOrWhiteSpace(StreamDownloadDir)) m["streamdownloaddir"] = StreamDownloadDir.Trim();
            string libJoined = SerializeLibraryFolders(LibraryFolders);
            if (!string.IsNullOrEmpty(libJoined)) m["libraryfolders"] = libJoined;
            string addonsJoined = SerializeStremioAddons(StremioAddons);
            if (!string.IsNullOrEmpty(addonsJoined)) m["stremioaddons"] = addonsJoined;
            if (Math.Abs(HideDelay - DefaultHideDelay) > 1e-9) m["barhide"] = HideDelay.ToString("0.###", CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(ExportFolder)) m["exportfolder"] = ExportFolder;
            if (!string.IsNullOrWhiteSpace(LastFolder)) m["lastfolder"] = LastFolder;
            if (!string.IsNullOrWhiteSpace(DiscordLink)) m["discordlink"] = DiscordLink;
            if (!string.IsNullOrWhiteSpace(DiscordClientId)) m["discordclientid"] = DiscordClientId.Trim();
            if (!string.IsNullOrWhiteSpace(AniListClientId)) m["anilistclientid"] = AniListClientId.Trim();
            if (!string.IsNullOrWhiteSpace(MalClientId)) m["malclientid"] = MalClientId.Trim();
            foreach (var a in ShortcutMap.Actions)
                if (!Shortcuts.IsDefault(a.Id)) m["key." + a.Id] = Shortcuts.Stored(a.Id);
            return m;
        }

        static readonly string[] KeyOrder =
        {
            "theme", "accent", "smoothui", "autocheckupdates", "lastupdatecheck", "window", "volume", "muted", "anime4k", "blackbars", "registered", "autoregister",
            "keepontop", "mini", "miniwindow", "pinstay", "screensharebar", "hold2x", "barhide", "showskip", "showanime4k", "showanime4konbar", "showcompare",
            "showbars", "showedit", "showqueue", "showcopy", "showspeed", "showrecent", "showrecentthumbs", "chapterticks", "seekpreview", "newwindow",
            "scrollstep", "seekshort", "seeklong", "zoomstep", "rememberzoomsession", "osdseconds", "autoskipintro", "autoskipoutro", "aniskip", "aniskipask", "renameformat", "renamepad", "lastfolder", "foldermenu", "taskbarbuttons", "taskbarprogress", "discordrpc", "discordclientid", "discordposter", "discordeptitle", "discordlink", "folderposters", "sourcesnewest", "animetitle", "sourcelang", "doh", "dohprovider",
            "trackwhen", "trackpercent", "trackminutes", "trackwatching", "trackanilist", "trackmal", "anilistclientid", "malclientid", "autosyncsubs", "autoloadstreamsubs", "resume",
            "smoothmotion", "dialogueboost", "nightmode", "eqpreset", "eqbands", "audiochannels", "audiobalance", "brightness", "contrast", "saturation", "gamma", "hue", "introskip", "autoplaynext", "queueorder", "queueshuffle", "queuerepeat", "snapkeyframes", "keeporiginalonsave", "originalsvaultmaxgb", "exportcopy",
            "exportfolder", "exportmb", "exportcap", "exportenc", "clipsize", "streaming", "nyaaurl", "rssfeeds", "streamtrackers", "hideanimeinmovies", "debridprovider", "debridapikey", "stremioaddons", "streamcache", "streamdownloaddir", "libraryfolders", "streamwindow", "subsourceapikey", "subdlapikey", "onlinesubprovider", "onlinesublang", "onlinesubhidehi", "onlinesubsavebeside", "onlinesubwindow", "watch", "audiolang", "sublang", "subfont",
            "subsize", "subpos", "subcolor", "suboutline", "subshadow", "subbox", "forceass",
        };

        public void Save() => Save(Paths.Settings);

        public void Save(string path)
        {
            if (SaveBlocked) return;
            lock (saveGate)
            {
                System.Threading.Mutex mtx = null;
                bool held = false;
                try
                {
                    mtx = new System.Threading.Mutex(false, "Blend.SettingsSave.v1");
                    try { held = mtx.WaitOne(2000); }
                    catch (System.Threading.AbandonedMutexException) { held = true; }

                    var current = ToMap();
                    Dictionary<string, string> toWrite;
                    if (baseline != null && File.Exists(path))
                    {
                        var disk = Load(path);
                        if (disk.SaveBlocked) return;
                        toWrite = disk.ToMap();
                        var allKeys = new HashSet<string>(baseline.Keys, StringComparer.OrdinalIgnoreCase);
                        foreach (var k in current.Keys) allKeys.Add(k);
                        foreach (var k in allKeys)
                        {
                            bool had = baseline.TryGetValue(k, out string oldVal);
                            bool has = current.TryGetValue(k, out string newVal);
                            if (had == has && string.Equals(oldVal, newVal, StringComparison.Ordinal)) continue;
                            if (has) { toWrite[k] = newVal; baseline[k] = newVal; }
                            else { toWrite.Remove(k); baseline.Remove(k); }
                        }
                    }
                    else
                    {
                        toWrite = current;
                        baseline = new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase);
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var sb = new StringBuilder();
                    sb.AppendLine("# Blend settings (safe to edit while Blend is closed)");
                    var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var k in KeyOrder)
                        if (toWrite.TryGetValue(k, out string val)) { sb.AppendLine(k + "=" + val); emitted.Add(k); }
                    foreach (var a in ShortcutMap.Actions)
                    {
                        string k = "key." + a.Id;
                        if (toWrite.TryGetValue(k, out string val)) { sb.AppendLine(k + "=" + val); emitted.Add(k); }
                    }
                    foreach (var kv in toWrite)
                        if (!emitted.Contains(kv.Key)) sb.AppendLine(kv.Key + "=" + kv.Value);

                    string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch (Exception ex) { Log.Crash(ex); }
                finally
                {
                    if (held) { try { mtx.ReleaseMutex(); } catch { } }
                    mtx?.Dispose();
                }
            }
        }
    }
}
