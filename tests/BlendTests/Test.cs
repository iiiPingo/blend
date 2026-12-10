using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Blend
{
    // BlendTests.exe            run every check (sandboxed: temp BLEND_DATA, HKCU\Software\Blend-Sandbox)
    // BlendTests.exe --filter NAME   run only the suites whose name contains NAME
    // BlendTests.exe render DIR draw the player, popups, setup card and settings offscreen in Dark and OLED
    // BlendTests.exe logo DIR   write the logo options (.svg per option, plus the options sheet as .svg and .png)
    // BlendTests.exe icon FILE  write the multi-size app icon
    // Run it through DeskRun.exe so nothing can ever appear on the main desktop. The window checks refuse to run
    // anywhere else.
    static partial class Test
    {
        static int pass, fail;
        static StreamWriter outFile;
        static string sandbox;
        static string only;      // --filter

        [STAThread]
        static int Main(string[] args)
        {
            // sandbox first, before anything reads a path or the registry
            sandbox = Path.Combine(Path.GetTempPath(), "blendtest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(sandbox);
            Environment.SetEnvironmentVariable("BLEND_DATA", Path.Combine(sandbox, "data"));
            FileAssoc.Root = @"Software\Blend-Sandbox";
            string of = Environment.GetEnvironmentVariable("BLEND_TEST_OUT");
            if (!string.IsNullOrEmpty(of)) outFile = new StreamWriter(of, false) { AutoFlush = true };
            try
            {
                if (args.Length >= 2 && args[0] == "icon") { Logo.WriteIco(args[1], 16, 20, 24, 32, 40, 48, 64, 128, 256); Say("icon written"); return 0; }
                if (args.Length >= 2 && args[0] == "render") { Render(args[1]); return 0; }
                if (args.Length >= 2 && args[0] == "logo") { LogoSheet.Write(args[1]); Say("logo options written"); return 0; }
                if (args.Length >= 2 && args[0] == "preview") { LogoSheet.WriteAccentPreview(args[1]); Say("logo preview written"); return 0; }
                if (args.Length >= 2 && args[0] == "--filter") only = args[1];
                Run("Paths", Paths_);
                Run("Settings", Settings_);
                Run("Anime4K", Anime4K_);
                Run("CropDetect", CropDetect_);
                Run("BlackBars", BlackBars_);
                Run("GitHub", GitHub_);
                Run("Installer", Installer_);
                Run("FolderList", FolderList_);
                Run("FileAssoc", FileAssoc_);
                Run("Smtc", Smtc_);
                Run("FrameCopy", FrameCopy_);
                Run("MpvOptions", MpvOptions_);
                Run("KeepAwake", KeepAwake_);
                Run("Startup", Startup_);
                Run("BottomBar", BottomBar_);
                Run("TopBar", TopBar_);
                Run("Navigation", Navigation_);
                Run("Subtitles", Subtitles_);
                Run("Tracks", Tracks_);
                Run("Gestures", Gestures_);
                Run("SpeedBoost", SpeedBoost_);
                Run("AutoHide", AutoHide_);
                Run("ChapterSkip", ChapterSkip_);
                Run("TrackPicker", TrackPicker_);
                Run("Shortcuts", Shortcuts_);
                Run("BarSettings", BarSettings_);
                Run("Volume", Volume_);
                Run("AutoRegister", AutoRegister_);
                Run("PopupMenu", PopupMenu_);
                Run("SettingsWindow", SettingsWindow_);
                Run("MediaProbe", MediaProbe_);
                Run("EditTimeline", EditTimeline_);
                Run("EditCrop", EditCrop_);
                Run("UpNextQueue", UpNextQueue_);
                Run("ExportPlan", ExportPlan_);
                Run("VideoExporter", VideoExporter_);
                Run("EditUI", EditUI_);
                Run("EditHistory", EditHistory_);
                Run("CropMath", CropMath_);
                Run("CropExport", CropExport_);
                Run("MuteExport", MuteExport_);
                Run("EditorBar", EditorBar_);
                Run("EditorShortcuts", EditorShortcuts_);
                Run("FasterBars", FasterBars_);
                Run("WindowFit", WindowFit_);
                Run("Zoom", Zoom_);
                Run("SubSync", SubSync_);
                Run("EditorPlayhead", EditorPlayhead_);
                Run("Logo", Logo_);
                Run("SeekScrubber", SeekScrubber_);
                Run("BlackBars11", BlackBars11_);
                Run("SubSync11", SubSync11_);
                Run("SubtitleMatcher", SubtitleMatcher_);
                Run("ResumeStore", ResumeStore_);
                Run("PlaybackFx", PlaybackFx_);
                Run("Stage2Logic", Stage2Logic_);
                Run("StageB", StageB_);
                Run("StageC", StageC_);
                Run("SpeedCycle", SpeedCycle_);
                Run("SafeSave", SafeSave_);
                Run("SafeSaveKeyframes", SafeSaveKeyframes_);
                Run("LockVideoShape", LockVideoShape_);
                Run("BugFixesAndUx11", BugFixesAndUx11_);
                Run("SpeedReset", SpeedReset_);
                Run("QueueStayOpenLogic", QueueStayOpenLogic_);
                Run("PictureValues", PictureValues_);
                Run("Blend11Extras", Blend11Extras_);
                Run("Anime", Anime_);
                Run("Round3Logic", Round3Logic_);
                Run("BlendStream", BlendStream_); Run("MediaNaming", MediaNaming_);
                Run("BlendPolish", BlendPolish_);
                Run("BlendRecent", BlendRecent_);
                Run("BlendStage2", BlendStage2_);
                Run("BlendQol", BlendQol_);
                Run("BlendAudioFx", BlendAudioFx_);
                Run("BlendEditorAudio", BlendEditorAudio_);
                Run("BlendOriginalsVault", BlendOriginalsVault_);
                Run("Blend17", Blend17_);
                Run("Blend17Season", Blend17Season_);
                Run("Blend17Anime", Blend17Anime_);
                Run("Blend17Mouse", Blend17Mouse_);
                Run("Blend17Sources", Blend17Sources_);
                Run("Blend17PosterHeaders", Blend17PosterHeaders_);
                Run("Blend17SniffChoice", Blend17SniffChoice_);
                Run("Blend17EmbedSniff", Blend17EmbedSniff_);
                Run("Blend17TitlesAndSubs", Blend17TitlesAndSubs_);
                Run("Blend17SubtitleSources", Blend17SubtitleSources_);
                Run("Blend17EpisodeApi", Blend17EpisodeApi_);
                Run("Blend17SvelteEpisodes", Blend17SvelteEpisodes_);
                Run("Blend17EpisodeThumbs", Blend17EpisodeThumbs_);
                Run("Blend17SourcesLook", Blend17SourcesLook_);
                Run("Blend17Doh", Blend17Doh_);
                Run("Blend17DohProxy", Blend17DohProxy_);
                Run("Blend17FolderPosters", Blend17FolderPosters_);
                Run("BlendStreamSub", BlendStreamSub_);
                Run("BlendBatchTests", BlendBatchTests_);
                Run("BlendFileActions", BlendFileActions_);
                Run("BlendSourcesLinkTests", BlendSourcesLinkTests_);
                if (OnHiddenDesktop) { Run("Blend17FolderPostersWindow", Blend17FolderPostersWindow_); Run("Blend17SourcesReopenWindow", Blend17SourcesReopenWindow_); Run("Blend17SniffForwardWindow", Blend17SniffForwardWindow_); Run("Blend17QualityWindow", Blend17QualityWindow_); Run("Blend17SourceSubsWindow", Blend17SourceSubsWindow_); Run("Blend17BlobSubtitlesWindow", Blend17BlobSubtitles_); Run("Blend17EpisodePagesWindow", Blend17EpisodePagesWindow_); Run("Blend17DisposedCoverWindow", Blend17DisposedCoverWindow_); Run("Blend17SwitchStopsWindow", Blend17SwitchStopsWindow_); Run("Blend17SourceStateWindow", Blend17SourceStateWindow_); Run("Blend17ListChooserWindow", Blend17ListChooserWindow_); Run("Blend17EpisodeCardsWindow", Blend17EpisodeCardsWindow_); Run("Blend17SourcesLookWindow", Blend17SourcesLookWindow_); Run("Blend17DohWindow", Blend17DohWindow_); Run("Blend17SourcesWindow", Blend17SourcesWindow_); Run("Blend17MouseWindow", Blend17MouseWindow_); Run("Blend17AnimeWindow", Blend17AnimeWindow_); Run("Blend17Window", Blend17Window_); Run("Blend17SeasonWindow", Blend17SeasonWindow_); Run("VideoInput", VideoInput_); Run("Window", Window_); Run("EditorWindow", EditorWindow_); Run("PinShape", PinShape_); Run("ZoomWindow", ZoomWindow_); Run("SubSyncWindow", SubSyncWindow_); Run("Stage1Window", Stage1Window_); Run("Stage2Window", Stage2Window_); Run("StageAFollowUp", StageAFollowUp_); Run("SpeedAndSmoothWindow", SpeedAndSmoothWindow_); Run("MultiWindowAccentIcon", MultiWindowAccentIcon_); Run("PerMonitorDpiDialogs", PerMonitorDpiDialogs_); Run("QueueReliability", QueueReliability_); Run("QueueOrderShuffleRepeat", QueueOrderShuffleRepeat_); Run("LockVideoShapeWindow", LockVideoShapeWindow_); Run("CloseVideoAndSkipLabelWindow", CloseVideoAndSkipLabelWindow_); Run("QueueStayOpen", QueueStayOpen_); Run("PictureWindow", PictureWindow_); Run("AnimeWindow", AnimeWindow_); Run("TaskbarButtons", TaskbarButtons_); Run("DiscordCard", DiscordCard_); Run("Round3Window", Round3Window_); Run("Round3Requests", Round3Requests_); Run("SyncLog", SyncLog_); Run("Blend12Audit", Blend12Audit_); Run("Blend12Stage2", Blend12Stage2_); Run("Blend12Stage3A", Blend12Stage3A_); Run("Blend12Stage3B", Blend12Stage3B_); Run("BlendStreamWindow", BlendStreamWindow_); Run("BlendRecentWindow", BlendRecentWindow_); }
                else if (only == null) { fail++; Say("  FAIL  window checks skipped: run this through DeskRun.exe"); }
                Say(pass + " checks, " + fail + " failed");
                return fail == 0 ? 0 : 1;
            }
            catch (Exception ex) { Say("CRASH " + ex); return 2; }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Blend-Sandbox", false); } catch { }
                try { Directory.Delete(sandbox, true); } catch { }
                outFile?.Dispose();
            }
        }

        static void Say(string s) { Console.WriteLine(s); outFile?.WriteLine(s); }
        static void Run(string name, Action a)
        {
            if (only != null && name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) return;
            try { a(); }
            catch (Exception ex) { fail++; Say("  FAIL  " + name + " threw " + ex); }
        }
        static void Ok(bool cond, string what) { if (cond) pass++; else { fail++; Say("  FAIL  " + what); } }
        static void Eq<T>(T want, T got, string what) => Ok(Equals(want, got), what + " (want " + want + ", got " + got + ")");

        // ---------------------------------------------------------------- checks
        static void Paths_()
        {
            Ok(Paths.Dir.StartsWith(sandbox), "BLEND_DATA moves the data folder");
            Ok(Paths.Tools.StartsWith(sandbox) && Paths.LibMpv.EndsWith(@"tools\libmpv-2.dll"), "tools under data");
            Ok(!Paths.Dir.Contains(@"AppData\Roaming\Blend"), "never the real %APPDATA%\\Blend");
        }

        static void Settings_()
        {
            string f = Path.Combine(sandbox, "s1.ini");
            var a = new Settings { Theme = "oled", Accent = "#FF5C9E", Window = new Rectangle(10, 20, -800, -600), Volume = 140, Muted = true, Anime4K = Anime4KMode.HQ, BlackBars = true, RegisteredPlayer = true };
            a.Save(f);
            var b = Settings.Load(f);
            Eq("oled", b.Theme, "theme round-trip");
            Eq("#FF5C9E", b.Accent, "accent round-trip");
            Eq(new Rectangle(10, 20, -800, -600), b.Window, "window round-trip");
            Eq(140, b.Volume, "volume round-trip");
            Ok(b.Muted && b.BlackBars && b.RegisteredPlayer, "flags round-trip");
            Eq(Anime4KMode.HQ, b.Anime4K, "anime4k round-trip");
            File.WriteAllText(f, "volume=999\ntheme=light\nanime4k=ultra\nnonsense\n=x\n");
            var c = Settings.Load(f);
            Eq(150, c.Volume, "volume clamps to 150");
            Eq("dark", c.Theme, "light/unknown theme falls back to dark");
            Eq(Anime4KMode.Off, c.Anime4K, "unknown anime4k = off");
            Ok(Settings.Load(Path.Combine(sandbox, "missing.ini")).Volume == 100, "missing file = defaults");
            var n = new Settings { KeepOnTop = true, Mini = true, MiniWindow = new Rectangle(5, 6, 480, 270), Hold2x = false, AudioLang = "jpn,ja", SubLang = "eng,en" };
            n.Subs.Font = "Segoe UI"; n.Subs.Size = 52; n.Subs.Position = 128; n.Subs.Color = "#FFE96B"; n.Subs.Outline = 3.5; n.Subs.Shadow = 1.5; n.Subs.Box = true; n.Subs.ForceAss = true;
            string f2 = Path.Combine(sandbox, "s2.ini");
            n.Save(f2);
            var m = Settings.Load(f2);
            Ok(m.KeepOnTop && m.Mini && !m.Hold2x && m.MiniWindow == new Rectangle(5, 6, 480, 270), "pin, mini and hold round-trip");
            Ok(m.AudioLang == "jpn,ja" && m.SubLang == "eng,en", "languages round-trip");
            Ok(m.Subs.Font == "Segoe UI" && m.Subs.Size == 52 && m.Subs.Position == 128 && m.Subs.Color == "#FFE96B" && m.Subs.Outline == 3.5 && m.Subs.Shadow == 1.5 && m.Subs.Box && m.Subs.ForceAss, "subtitle style round-trip");
            File.WriteAllText(f2, "subsize=900\nsubpos=-4\nsubcolor=banana\nsuboutline=x\nsubshadow=99\n");
            var q = Settings.Load(f2);
            Ok(q.Subs.Size == SubtitleStyle.MaxSize && q.Subs.Position == SubtitleStyle.MinPosition && q.Subs.Color == "#FFFFFF" && q.Subs.Outline == 2 && q.Subs.Shadow == 8, "bad subtitle values are clamped");
            Ok(!q.Subs.ForceAss && q.Hold2x && !q.KeepOnTop, "defaults: ASS protected, hold on, pin off");
            // a file we can't read is never overwritten with defaults
            File.WriteAllText(f, "volume=33\n");
            Settings d;
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) d = Settings.Load(f);
            Ok(d.SaveBlocked, "unreadable file blocks saving");
            d.Volume = 77; d.Save(f);
            Ok(File.ReadAllText(f).Contains("volume=33"), "blocked save leaves the file alone");
        }

        static void Anime4K_()
        {
            Eq(0, Anime4K.Files(Anime4KMode.Off).Length, "Off has no shaders");
            foreach (var m in new[] { Anime4KMode.Fast, Anime4KMode.Balanced, Anime4KMode.HQ })
            {
                var f = Anime4K.Files(m);
                Eq(6, f.Length, m + " chain length");
                Eq("Anime4K_Clamp_Highlights.glsl", f[0], m + " starts with Clamp");
                Ok(f.Contains("Anime4K_AutoDownscalePre_x2.glsl") && f.Contains("Anime4K_AutoDownscalePre_x4.glsl"), m + " has the downscalers");
                Eq(m, Anime4K.Parse(Anime4K.Name(m)), m + " name round-trip");
            }
            Ok(Anime4K.Files(Anime4KMode.HQ).Contains("Anime4K_Restore_CNN_VL.glsl") && Anime4K.Files(Anime4KMode.HQ).Contains("Anime4K_Upscale_CNN_x2_VL.glsl"), "HQ = VL");
            Ok(Anime4K.Files(Anime4KMode.Fast).Contains("Anime4K_Upscale_CNN_x2_S.glsl"), "Fast ends with S");
            // every name exists in the official Anime4K_v4.0.zip (listed from the real release)
            var inZip = new HashSet<string>(new[] { "AutoDownscalePre_x2", "AutoDownscalePre_x4", "Clamp_Highlights", "Restore_CNN_L", "Restore_CNN_M", "Restore_CNN_S", "Restore_CNN_VL", "Restore_CNN_UL",
                "Upscale_CNN_x2_L", "Upscale_CNN_x2_M", "Upscale_CNN_x2_S", "Upscale_CNN_x2_VL", "Upscale_CNN_x2_UL" }.Select(n => "Anime4K_" + n + ".glsl"));
            Ok(Anime4K.Required.All(inZip.Contains), "all shader names exist in the release zip");
            string list = Anime4K.ShaderList(Anime4KMode.Fast, @"C:\x y\anime4k");
            Eq(6, list.Split(';').Length, "shader list uses ; separators");
            Ok(list.StartsWith(@"C:\x y\anime4k\Anime4K_Clamp"), "shader list has full paths");

            var p = new FakePlayer();
            var c = new Anime4KController(p, @"D:\s", Anime4KMode.Off);
            c.Apply();
            Eq("", p.Get("glsl-shaders"), "Off clears shaders");
            c.BeginCompare();
            Ok(!c.Comparing, "compare does nothing while Off");
            c.SetMode(Anime4KMode.HQ);
            Ok(p.Get("glsl-shaders").Contains("CNN_x2_VL"), "HQ applied live");
            c.BeginCompare();
            Ok(c.Comparing && p.Get("glsl-shaders") == "", "holding compare shows the original");
            c.EndCompare();
            Ok(!c.Comparing && p.Get("glsl-shaders").Contains("CNN_x2_VL"), "release restores the upscale");
            c.BeginCompare(); c.SetMode(Anime4KMode.Fast);
            Ok(!c.Comparing && p.Get("glsl-shaders").Contains("CNN_x2_S"), "changing mode ends compare");
        }

        const string CropLog = @"[Parsed_cropdetect_0 @ 0000] x1:0 x2:1919 y1:140 y2:939 w:1920 h:800 x:0 y:140 pts:1 t:0.04 limit:0.094 crop=1920:800:0:140
[Parsed_cropdetect_0 @ 0000] x1:0 x2:1919 y1:140 y2:939 w:1920 h:800 x:0 y:140 pts:2 t:0.08 limit:0.094 crop=1920:800:0:140
[Parsed_cropdetect_0 @ 0000] x1:0 x2:1919 y1:138 y2:941 w:1920 h:800 x:0 y:140 pts:3 t:0.12 limit:0.094 crop=1920:804:0:138";

        static void CropDetect_()
        {
            var r = CropDetect.Parse(CropLog);
            Eq(3, r.Count, "parses every crop line");
            var pick = CropDetect.Pick(r, 1920, 1080);
            Ok(pick.HasValue && pick.Value.ToMpv() == "1920x800+0+140", "picks the most common crop: " + pick);
            Ok(!CropDetect.Pick(new[] { new CropRect(1920, 1080, 0, 0) }, 1920, 1080).HasValue, "full frame = no bars");
            Ok(!CropDetect.Pick(new[] { new CropRect(1916, 1078, 2, 0) }, 1920, 1080).HasValue, "a few pixels = no bars");
            Ok(!CropDetect.Pick(new[] { new CropRect(200, 100, 0, 0) }, 1920, 1080).HasValue, "a black scene is not bars");
            var mixed = new[] { new CropRect(1920, 800, 0, 140), new CropRect(1440, 1080, 240, 0), new CropRect(1920, 1040, 0, 20), new CropRect(1800, 900, 60, 90) };
            Ok(!CropDetect.Pick(mixed, 1920, 1080).HasValue, "samples that disagree = leave it");
            var pillar = CropDetect.Pick(Enumerable.Repeat(new CropRect(1440, 1080, 240, 0), 5), 1920, 1080);
            Ok(pillar.HasValue && pillar.Value.X == 240, "pillarbox found");
            Eq(0.0, CropDetect.Panscan(1920, 800, 1600, 900), "2.4:1 in a 16:9 window keeps its shape");
            Eq(1.0, CropDetect.Panscan(1920, 1040, 1600, 900), "nearly the window's shape fills it");
            Eq(3, CropDetect.Times(1440).Length, "3 sample points on a long video");
            Ok(CropDetect.Args(@"C:\a b\c.mkv", "288").Contains("\"C:\\a b\\c.mkv\"") && CropDetect.Args("x", "1").Contains("cropdetect=limit=0.094"), "ffmpeg args quoted");
        }

        static void BlackBars_()
        {
            var p = new FakePlayer();
            p.State.Path = @"C:\v\a.mkv"; p.State.Idle = false; p.State.Duration = 1400; p.State.VideoW = 1920; p.State.VideoH = 1080;
            int calls = 0;
            var bb = new BlackBars(p, () => Task.FromResult<string>(null))
            {
                SampleOverride = (f, d) => { calls++; return Task.FromResult(CropDetect.Parse(CropLog)); },
            };
            string msg = bb.SetAsync(true, 1600, 900).GetAwaiter().GetResult();
            Ok(msg == null && p.Get("video-crop") == "1920x800+0+140", "On crops the bars");
            Eq("0", p.Get("panscan"), "wide film stays letterboxed by the window shape");
            bb.SetAsync(false, 1600, 900).GetAwaiter().GetResult();
            Ok(p.Get("video-crop") == "" && p.Get("panscan") == "0", "Off puts everything back");
            bb.SetAsync(true, 1600, 900).GetAwaiter().GetResult();
            Eq(1, calls, "second toggle uses the cache (ffmpeg runs once per file)");
            bb.Refit(1920, 800);
            Eq("1", p.Get("panscan"), "resize to the film's shape fills");
            p.State.Path = @"C:\v\b.mkv";
            var nb = new BlackBars(p, () => Task.FromResult<string>(null)) { SampleOverride = (f, d) => Task.FromResult(new List<CropRect> { new CropRect(1920, 1080, 0, 0) }) };
            Eq("No black bars in this video", nb.SetAsync(true, 1600, 900).GetAwaiter().GetResult(), "no bars says so");
            var broken = new BlackBars(p, () => Task.FromResult<string>(null)) { SampleOverride = (f, d) => throw new IOException("x") };
            Eq("Couldn't check for black bars", broken.SetAsync(true, 1600, 900).GetAwaiter().GetResult(), "ffmpeg failure is a message, not a crash");
        }

        const string ReleaseJson = @"{""assets"":[
 {""browser_download_url"": ""https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-aarch64-20261111-git-bcde6b93cc.7z""},
 {""browser_download_url"": ""https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-v3-20261111-git-bcde6b93cc.7z""},
 {""browser_download_url"": ""https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-x86_64-20261111-git-bcde6b93cc.7z""},
 {""browser_download_url"": ""https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-20261111-git-bcde6b93cc.7z""}]}";

        static void GitHub_()
        {
            Eq(4, GitHubRelease.Urls(ReleaseJson).Length, "reads every asset url");
            Eq("https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-20261111-git-bcde6b93cc.7z",
                GitHubRelease.Pick(ReleaseJson, GitHubRelease.MpvAsset), "picks the plain x86_64 dev build");
            Ok(GitHubRelease.Pick("{}", GitHubRelease.MpvAsset) == null, "no asset = null");
        }

        static string Tar => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
        static void TarCreate(string archive, string dir, string args)
        {
            var psi = new ProcessStartInfo(Tar, args + " -cf \"" + archive + "\" -C \"" + dir + "\" .") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi)) p.WaitForExit(60000);
        }

        static void Installer_()
        {
            // fake archives built locally with Windows' tar: a 7z with libmpv-2.dll in a subfolder, a zip of shaders
            string src = Path.Combine(sandbox, "src-mpv"), sh = Path.Combine(sandbox, "src-shaders");
            Directory.CreateDirectory(Path.Combine(src, "bin"));
            File.WriteAllBytes(Path.Combine(src, "bin", "libmpv-2.dll"), Enumerable.Repeat((byte)7, 1200 * 1024).ToArray());
            File.WriteAllText(Path.Combine(src, "readme.txt"), "x");
            Directory.CreateDirectory(sh);
            foreach (var f in Anime4K.Required) File.WriteAllText(Path.Combine(sh, f), "//!HOOK MAIN");
            string mpv7z = Path.Combine(sandbox, "fake.7z"), shZip = Path.Combine(sandbox, "fake.zip");
            TarCreate(mpv7z, src, "--format 7zip");
            TarCreate(shZip, sh, "--format zip");
            Ok(File.Exists(mpv7z) && File.Exists(shZip), "made fake archives");

            string tools = Path.Combine(sandbox, "tools1");
            var ins = new ToolInstaller(tools) { RetryDelaysMs = new[] { 1, 1 } };
            int failsLeft = 1, downloads = 0;
            ins.FetchTextOverride = url => Task.FromResult(ReleaseJson);
            ins.DownloadOverride = (url, dest, ct) =>
            {
                downloads++;
                if (url.EndsWith(".7z") && failsLeft-- > 0) throw new IOException("network blip");
                File.Copy(url.EndsWith(".7z") ? mpv7z : shZip, dest, true);
                return Task.CompletedTask;
            };
            var steps = new List<string>();
            ins.EnsurePlayerAsync(p => steps.Add(p.Text), CancellationToken.None).GetAwaiter().GetResult();
            Ok(ins.MpvReady, "libmpv installed from a 7z (after one retry)");
            Ok(ins.ShadersReady, "shaders installed from the zip");
            Eq(3, downloads, "one failed + two good downloads");
            Ok(!Directory.EnumerateFileSystemEntries(tools).Any(e => e.EndsWith(".part") || e.EndsWith(".7z") || e.EndsWith(".zip") || Path.GetFileName(e).StartsWith("unpack-")), "no leftovers in tools");
            Ok(!File.Exists(Path.Combine(tools, "readme.txt")), "only the wanted file is kept");
            Ok(steps.Contains("Unpacking the player engine") && steps.Last() == "Ready", "progress reported");

            // nothing to do the second time
            downloads = 0;
            ins.EnsurePlayerAsync(p => { }, CancellationToken.None).GetAwaiter().GetResult();
            Eq(0, downloads, "already installed = no downloads");

            // always failing: gives up after the retries, leaves nothing half-installed
            var bad = new ToolInstaller(Path.Combine(sandbox, "tools2")) { RetryDelaysMs = new[] { 1, 1 } };
            int tries = 0;
            bad.FetchTextOverride = url => Task.FromResult(ReleaseJson);
            bad.DownloadOverride = (url, dest, ct) => { tries++; File.WriteAllText(dest, "half"); throw new IOException("offline"); };
            bool threw = false;
            try { bad.EnsurePlayerAsync(p => { }, CancellationToken.None).GetAwaiter().GetResult(); } catch (IOException) { threw = true; }
            Ok(threw && tries == 3, "3 tries, then the error reaches the setup card");
            Ok(!bad.MpvReady && !File.Exists(bad.MpvPath), "no half-installed dll");

            // a broken archive is an error, not an empty install
            var junk = new ToolInstaller(Path.Combine(sandbox, "tools3")) { RetryDelaysMs = new int[0] };
            junk.FetchTextOverride = url => Task.FromResult(ReleaseJson);
            junk.DownloadOverride = (url, dest, ct) => { File.WriteAllText(dest, "not an archive"); return Task.CompletedTask; };
            threw = false;
            try { junk.EnsurePlayerAsync(p => { }, CancellationToken.None).GetAwaiter().GetResult(); } catch (IOException) { threw = true; }
            Ok(threw && !junk.MpvReady, "a broken download fails cleanly");

            Ok(ToolInstaller.PourFfmpeg.EndsWith(@"Pour\bin\ffmpeg.exe"), "reuses Pour's ffmpeg location");
        }

        static void FolderList_()
        {
            var files = new[] { @"C:\v\Show 10.mkv", @"C:\v\Show 2.mkv", @"C:\v\Show 1.mkv", @"C:\v\notes.txt", @"C:\v\Show 3.srt", @"C:\v\Clip.MP4" };
            var sorted = FolderList.Sorted(files);
            Eq(4, sorted.Count, "only videos");
            Eq(@"C:\v\Clip.MP4|C:\v\Show 1.mkv|C:\v\Show 2.mkv|C:\v\Show 10.mkv", string.Join("|", sorted), "Explorer order (2 before 10)");
            Eq(@"C:\v\Show 10.mkv", FolderList.Neighbour(@"C:\v\show 2.mkv", 1, sorted), "next");
            Eq(@"C:\v\Show 1.mkv", FolderList.Neighbour(@"C:\v\Show 2.mkv", -1, sorted), "previous");
            Ok(FolderList.Neighbour(@"C:\v\Show 10.mkv", 1, sorted) == null, "no next after the last");
            Ok(FolderList.IsSubtitle("a.ASS") && !FolderList.IsSubtitle("a.mkv") && FolderList.IsVideo("x.webm"), "type checks");
        }

        static void FileAssoc_()
        {
            string exe = @"C:\Apps\Blend\Blend.exe";
            Ok(FileAssoc.Root == @"Software\Blend-Sandbox", "tests write only to the sandbox key");
            Ok(!FileAssoc.IsRegistered(), "starts unregistered");
            FileAssoc.Register(exe);
            Ok(FileAssoc.IsRegistered(), "registered");
            var hk = Registry.CurrentUser;
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\Blend.Video\shell\open\command"))
                Eq("\"C:\\Apps\\Blend\\Blend.exe\" \"%1\"", k?.GetValue("") as string, "open command");
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\Blend\Capabilities\FileAssociations"))
                Ok(k != null && FolderList.VideoExts.All(x => (k.GetValue(x) as string) == "Blend.Video"), "capabilities list every video type");
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\.mkv\OpenWithProgids"))
                Ok(k != null && k.GetValueNames().Contains("Blend.Video"), "Open with entry");
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\RegisteredApplications"))
                Eq(@"Software\Blend-Sandbox\Blend\Capabilities", k?.GetValue("Blend") as string, "RegisteredApplications points at capabilities");
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\Applications\Blend.exe\SupportedTypes"))
                Ok(k != null && k.GetValueNames().Contains(".webm"), "SupportedTypes");
            // something else already in .mp4 survives Unregister
            using (var k = hk.CreateSubKey(@"Software\Blend-Sandbox\Classes\.mp4\OpenWithProgids")) k.SetValue("Other.App", "");
            FileAssoc.Unregister(exe);
            Ok(!FileAssoc.IsRegistered(), "unregistered");
            Ok(hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\Blend.Video") == null && hk.OpenSubKey(@"Software\Blend-Sandbox\Blend") == null
                && hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\Applications\Blend.exe") == null, "everything Blend wrote is gone");
            Ok(hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\.mkv") == null, "empty extension keys removed");
            using (var k = hk.OpenSubKey(@"Software\Blend-Sandbox\Classes\.mp4\OpenWithProgids"))
                Ok(k != null && k.GetValueNames().Contains("Other.App") && !k.GetValueNames().Contains("Blend.Video"), "other apps' entries kept");
        }

        static void Smtc_()
        {
            var s = new PlayState();
            Eq(Smtc.Status.Closed, Smtc.StatusFor(s), "no file = closed");
            s.Path = "a.mkv"; s.Idle = false; s.Paused = false;
            Eq(Smtc.Status.Playing, Smtc.StatusFor(s), "playing");
            s.Paused = true;
            Eq(Smtc.Status.Paused, Smtc.StatusFor(s), "paused");
            s.Eof = true;
            Eq(Smtc.Status.Stopped, Smtc.StatusFor(s), "ended = stopped");
            Ok(SmtcHandler.Answers(new Guid("0557e996-7b23-5bae-aa81-ea0d671143a4")), "handler answers its delegate IID");
            Ok(SmtcHandler.Answers(new Guid("00000000-0000-0000-c000-000000000046")) && SmtcHandler.Answers(new Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")), "IUnknown + IAgileObject");
            Ok(!SmtcHandler.Answers(new Guid("00000003-0000-0000-c000-000000000046")), "no IMarshal");
            Eq(0, (int)SmtcButton.Play, "button ids"); Eq(6, (int)SmtcButton.Next, "next id"); Eq(7, (int)SmtcButton.Previous, "previous id");
        }

        static RawFrame Solid(int w, int h, byte b, byte g, byte r)
        {
            var f = new RawFrame { Width = w, Height = h, Stride = w * 4 + 8, Data = new byte[(w * 4 + 8) * h] };
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = y * f.Stride + x * 4; f.Data[i] = b; f.Data[i + 1] = g; f.Data[i + 2] = r; }
            return f;
        }

        static void FrameCopy_()
        {
            Eq("window", FrameCopy.Mode(false, true), "upscaled = what's on screen");
            Eq("window", FrameCopy.Mode(true, true), "upscaled with subs");
            Eq("video", FrameCopy.Mode(false, false), "clean original = no subs");
            Eq("subtitles", FrameCopy.Mode(true, false), "original with subs");
            Eq(new Rectangle(0, 60, 1600, 780), FrameCopy.VideoRect(1600, 900, 1600, 900, 0, 60, 0, 60), "cuts the letterbox margins");
            Eq(new Rectangle(0, 120, 3200, 1560), FrameCopy.VideoRect(3200, 1800, 1600, 900, 0, 60, 0, 60), "scales to the capture size");
            Eq(new Rectangle(0, 0, 800, 600), FrameCopy.VideoRect(800, 600, 0, 0, 0, 0, 0, 0), "no osd info = whole frame");

            using (var bmp = FrameCopy.ToBitmap(Solid(4, 3, 10, 20, 30)))
            {
                var c = bmp.GetPixel(3, 2);
                Ok(bmp.Width == 4 && bmp.Height == 3 && c.R == 30 && c.G == 20 && c.B == 10, "bgr0 -> bitmap");
            }
            var p = new FakePlayer { Frame = Solid(1600, 900, 0, 0, 200) };
            p.Props["sub-visibility"] = "yes";
            p.Props["osd-dimensions/w"] = "1600"; p.Props["osd-dimensions/h"] = "900";
            p.Props["osd-dimensions/mt"] = "60"; p.Props["osd-dimensions/mb"] = "60"; p.Props["osd-dimensions/ml"] = "0"; p.Props["osd-dimensions/mr"] = "0";
            using (var clean = FrameCopy.Capture(p, false, true))
            {
                Eq("no", p.SubsAtScreenshot, "subs hidden during the upscaled capture");
                Eq("yes", p.Get("sub-visibility"), "subs back on after");
                Eq(new Size(1600, 780), clean.Size, "margins cut from the capture");
            }
            p.Props["sub-visibility"] = "no";
            using (FrameCopy.Capture(p, false, true)) { }
            Eq("no", p.Get("sub-visibility"), "subs he had off stay off");
            p.Props["sub-visibility"] = "yes";
            using (FrameCopy.Capture(p, true, true)) Eq("yes", p.SubsAtScreenshot, "with subtitles keeps them");
            using (FrameCopy.Capture(p, false, false)) Eq("video", p.LastScreenshotMode, "Anime4K off = full-size clean frame");
            p.Frame = null;
            Ok(FrameCopy.Capture(p, false, false) == null, "no picture = null, no crash");
        }

        static void MpvOptions_()
        {
            var o = MpvPlayer.Options(1234, 200);
            var d = new Dictionary<string, string>();
            for (int i = 0; i < o.GetLength(0); i++) d[o[i, 0]] = o[i, 1];
            Eq("1234", d["wid"], "draws into Blend's panel");
            Eq("no", d["config"], "no mpv.conf");
            Eq("no", d["load-scripts"], "no scripts");
            Eq("no", d["osc"], "no OSC");
            Eq("no", d["input-default-bindings"], "no built-in key bindings");
            Eq("no", d["input-vo-keyboard"], "keys stay with Blend");
            Eq("no", d["input-cursor"], "no mouse gestures");
            Eq("150", d["volume-max"], "volume to 150%");
            Eq("150", d["volume"], "start volume clamps");
            Eq("auto-safe", d["hwdec"], "hardware decoding");
            Eq("gpu-next", d["vo"], "gpu-next (HDR tone mapping)");
            Eq("auto", d["tone-mapping"], "tone mapping on");
            Eq("0", d["osd-level"], "no OSD text over the video");
            Eq("no", d["sub-ass-override"], "styled .ASS stays as written");
            Eq("yes", d["sub-use-margins"], "plain subtitles may use the black bars");
        }

        static void KeepAwake_()
        {
            var calls = new List<uint>();
            KeepAwake.SetOverride = f => { calls.Add(f); return 0; };
            KeepAwake.Set(true); KeepAwake.Set(true); KeepAwake.Set(false);
            KeepAwake.SetOverride = null;
            Eq(2, calls.Count, "only changes call Windows");
            Eq(0x80000003u, calls[0], "playing: display + system required");
            Eq(0x80000000u, calls[1], "paused: released");
        }

        static bool Overlaps(IReadOnlyDictionary<string, Rectangle> h)
        {
            var keys = h.Keys.Where(k => k != "seek").ToList();
            for (int i = 0; i < keys.Count; i++) for (int j = i + 1; j < keys.Count; j++) if (h[keys[i]].IntersectsWith(h[keys[j]])) return true;
            return false;
        }

        static void BottomBar_()
        {
            Eq("0:00", BottomBar.Time(0), "time 0");
            Eq("1:05", BottomBar.Time(65.9), "time m:ss");
            Eq("1:02:03", BottomBar.Time(3723), "time h:mm:ss");
            Eq("1x", BottomBar.SpeedText(1), "speed text");
            Eq("1.25x", BottomBar.SpeedText(1.25), "speed text with decimals");
            using (var b = new BottomBar(1f) { Width = 1100, HasFile = true, Duration = 1440, ShowSkip = true })
            {
                var h = b.Hits;
                foreach (var k in new[] { "play", "skip", "mute", "volume", "time", "anime4k", "compare", "bars", "copy", "audio", "subs", "speed", "more", "full", "seek" })
                    Ok(h.ContainsKey(k), "bar has " + k);
                Ok(!h.ContainsKey("open"), "no Open button while playing");
                // every width, every scale: nothing overlaps, nothing falls off, the essentials stay
                bool clean = true, inside = true, essential = true;
                foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
                    using (var x = new BottomBar(scale) { HasFile = true, Duration = 7200, ShowSkip = true })
                        for (int w = (int)(320 * scale); w <= (int)(1140 * scale); w += 7)
                        {
                            x.Width = w;
                            var hh = x.Hits;
                            if (Overlaps(hh)) clean = false;
                            if (hh.Values.Any(r => r.Left < 0 || r.Right > w)) inside = false;
                            if (!hh.ContainsKey("play") || !hh.ContainsKey("more") || !hh.ContainsKey("full") || !hh.ContainsKey("seek")) essential = false;
                        }
                Ok(clean, "no two controls overlap at any width or scale");
                Ok(inside, "everything stays inside the bar");
                Ok(essential, "play, more, fullscreen and seek are always there");
                using (var f = Theme.UiSemi(9f))
                    foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
                        using (var x = new BottomBar(scale) { Width = (int)(1100 * scale) })
                        {
                            int need = TextRenderer.MeasureText("Anime4K", f).Width + TextRenderer.MeasureText("Balanced", f).Width;
                            Ok(x.Hits["anime4k"].Width >= need * Math.Min(1f, scale), "Anime4K pill fits its longest label at " + scale);
                        }
                b.Width = 360;
                Ok(!b.Shows("volume") && !b.Shows("compare") && b.Shows("play"), "narrow bar drops the extras first");
                b.Width = 464;
                Ok(!b.Shows("anime4k") && b.Shows("mute") && b.Shows("speed") && b.Shows("skip"), "mini-player width: small buttons fill the room the pill left");
                b.Width = 1100; b.HasFile = false;
                Ok(b.Hits.ContainsKey("open") && !b.Hits.ContainsKey("skip"), "Open button, no Skip intro with no video");
                var fired = new List<string>();
                b.HasFile = true;
                b.PlayPause += () => fired.Add("play"); b.SkipIntro += () => fired.Add("skip"); b.FullscreenToggle += () => fired.Add("full");
                b.MoreMenu += r => fired.Add("more"); b.AudioMenu += r => fired.Add("audio"); b.SubsMenu += r => fired.Add("subs"); b.SpeedMenu += r => fired.Add("speed");
                foreach (var k in new[] { "play", "skip", "full", "more", "audio", "subs", "speed" }) b.Press(k);
                Eq("play,skip,full,more,audio,subs,speed", string.Join(",", fired), "each button raises its own event");
            }
        }

        // what Program does before the window opens, on a thread of its own as in a real launch
        static void Startup_()
        {
            Exception error = null;
            System.Threading.SynchronizationContext context = null;
            var t = new System.Threading.Thread(() =>
            {
                try { Startup.PrepareUiThread(); context = System.Threading.SynchronizationContext.Current; }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();
            Ok(error == null, "startup runs on a fresh UI thread: " + error?.Message);
            Ok(context is WindowsFormsSynchronizationContext, "and gives it a Windows Forms context");
        }

        static void TopBar_()
        {
            using (var t = new TopBar(1.25f) { Width = 900 })
            {
                var h = t.Hits;
                Ok(new[] { "pin", "settings", "min", "max", "close" }.All(h.ContainsKey) && !Overlaps(h), "top bar buttons, no overlap");
                Ok(h["close"].Right == 900 && h["pin"].X < h["settings"].X && h["settings"].X < h["min"].X, "pin, settings, then the window buttons");
                Ok(t.TitleRect.Width > 200, "room for the file name");
                Eq(Native.HTTOP, t.EdgeAt(new Point(300, 1)), "top edge resizes");
                Eq(Native.HTTOPRIGHT, t.EdgeAt(new Point(899, 1)), "corner resizes");
                Eq(0, t.EdgeAt(new Point(300, 20)), "the rest of the bar drags");
                t.Maximized = true;
                Eq(0, t.EdgeAt(new Point(300, 1)), "no resize edge when maximized");
                t.Maximized = false; t.Mini = true; t.Width = 425;
                Ok(!t.Hits.ContainsKey("max") && t.Hits.ContainsKey("pin") && t.Hits.ContainsKey("close"), "mini-player: pin and close, no maximize");
                Ok(t.Tip("pin").Contains("Mini-player"), "pin tooltip says mini-player");
            }
            MainForm.OverlayLayout(new Rectangle(100, 50, 1600, 900), 1f, out var top, out var bottom);
            Eq(new Rectangle(100, 50, 1600, 44), top, "top bar spans the video");
            Ok(bottom.Width == BottomBar.MaxWidth && bottom.Bottom == 950 - 14 && Math.Abs((bottom.X - 100) - (1700 - bottom.Right)) <= 1, "bottom bar floats centred: " + bottom);
            MainForm.OverlayLayout(new Rectangle(0, 0, 400, 225), 1f, out top, out bottom);
            Ok(bottom.X == 8 && bottom.Width == 384 && bottom.Top > top.Bottom, "mini: bars fit without touching");
        }

        static void Navigation_()
        {
            var ch = new List<double> { 0, 90, 600, 1300 };
            Ok(Navigation.HasMarkers(ch) && !Navigation.HasMarkers(new List<double>()) && !Navigation.HasMarkers(new List<double> { 0 }), "a lone start marker is no chapter list");
            Eq(90d, Navigation.Next(ch, 10), "next from the cold open = end of the intro");
            Eq(600d, Navigation.Next(ch, 89.5), "just before a marker jumps past it");
            Ok(Navigation.Next(ch, 1350) == null, "nothing after the last marker");
            Eq(90d, Navigation.Previous(ch, 300), "previous restarts the chapter first");
            Eq(0d, Navigation.Previous(ch, 91), "pressed again goes one back");
            Eq(0d, Navigation.Previous(ch, 1), "never before the start");
            var p = new FakePlayer();
            p.State.Chapters.AddRange(ch); p.State.Position = 20;
            Navigation.Jump(p, 1);
            Eq("seek 90 absolute+exact", p.Log.Last(), "skip intro jumps to the next chapter");
            p.State.Chapters.Clear();
            Eq("+85s", Navigation.Jump(p, 1), "no markers: +85s");
            Eq("seek 85 relative+exact", p.Log.Last(), "no markers seeks 85 ahead");
            Navigation.Jump(p, -1);
            Eq("seek -85 relative+exact", p.Log.Last(), "previous without markers goes back 85");
            p.State.Chapters.AddRange(ch); p.State.Position = 1350;
            Navigation.Jump(p, 1);
            Eq("seek 85 relative+exact", p.Log.Last(), "past the last marker: +85s");
        }

        static Dictionary<string, string> Props(SubtitleStyle s, bool ass) => Subtitles.Properties(s, ass).ToDictionary(k => k.Key, k => k.Value);

        static void Subtitles_()
        {
            var u = new SubtitleStyle();
            var d = Props(u, false);
            Eq("no", d["sub-ass-override"], "default protects .ASS");
            Eq("no", d["sub-ass-force-margins"], "default leaves .ASS margins");
            Eq("100", d["sub-pos"], "normal position");
            Eq("outline-and-shadow", d["sub-border-style"], "no box by default");
            Eq("0", d["sub-shadow-offset"], "no shadow by default");
            u.Position = 130; u.Size = 52; u.Outline = 3.5; u.Color = "#FFE96B"; u.Font = "Segoe UI"; u.Box = true;
            d = Props(u, false);
            Eq("130", d["sub-pos"], "plain subtitles move into the black bar");
            Eq("52|3.5|#FFE96B|Segoe UI", d["sub-font-size"] + "|" + d["sub-outline-size"] + "|" + d["sub-color"] + "|" + d["sub-font"], "size, outline, colour, font");
            Eq("background-box|" + Subtitles.BoxColor + "|4", d["sub-border-style"] + "|" + d["sub-back-color"] + "|" + d["sub-shadow-offset"], "translucent box with padding");
            d = Props(u, true);
            Eq("100", d["sub-pos"], "a styled .ASS track is never moved");
            Eq("no", d["sub-ass-override"], "nor restyled");
            u.ForceAss = true;
            d = Props(u, true);
            Eq("force|130|yes", d["sub-ass-override"] + "|" + d["sub-pos"] + "|" + d["sub-ass-force-margins"], "Force style on .ASS applies it all");
            u.Reset();
            Ok(u.IsDefault && !u.ForceAss, "one-click reset");

            var p = new FakePlayer();
            for (int i = 0; i < 10; i++) Subtitles.Nudge(p, "sub-delay", 0.1);
            Eq("1", p.Get("sub-delay"), "ten +0.1s taps = 1s");
            for (int i = 0; i < 10; i++) Subtitles.Nudge(p, "sub-delay", -0.1);
            Eq("0", p.Get("sub-delay"), "and ten back = exactly 0");
            Subtitles.Nudge(p, "audio-delay", -0.05);
            Eq("-0.05", p.Get("audio-delay"), "audio sync -50ms");
            Eq("-50ms", Subtitles.AudioDelayText(-0.05), "audio delay text");
            Eq("+0.3s", Subtitles.SubDelayText(0.3), "sub delay text");
            Subtitles.ResetDelay(p, "sub-delay");
            Eq("0", p.Get("sub-delay"), "reset sync");

            p.State.Tracks.Add(new MediaTrack { Id = 1, Type = "sub", Codec = "ass", Selected = true });
            Ok(Subtitles.AssSelected(p.State), "spots a picked .ASS track");
            u.Position = 140;
            Subtitles.Apply(p, u);
            Eq("100", p.Get("sub-pos"), "apply respects the .ASS track");
            p.State.Tracks[0].Codec = "subrip";
            Subtitles.Apply(p, u);
            Eq("140", p.Get("sub-pos"), "and moves .srt");

            Languages.Apply(p, WatchMode.Custom, "jpn,ja", "eng,en");
            Ok(p.Get("alang") == "jpn,ja" && p.Get("slang") == "eng,en", "preferred languages reach mpv");
            Eq("Japanese", Languages.Name("jpn,ja"), "language name");
            Eq("Auto", Languages.Name(""), "auto");
            Eq("English", Languages.ForTag("en-US"), "tag with region");
            Eq("xyz", Languages.ForTag("xyz"), "unknown tag shows itself");
            Ok(Languages.All.All(l => !l.Key.Contains("\u2014")), "plain labels");
        }

        static void Tracks_()
        {
            var props = new Dictionary<string, string>
            {
                { "track-list/count", "3" },
                { "track-list/0/id", "1" }, { "track-list/0/type", "video" },
                { "track-list/1/id", "1" }, { "track-list/1/type", "audio" }, { "track-list/1/lang", "jpn" }, { "track-list/1/codec", "aac" }, { "track-list/1/selected", "yes" },
                { "track-list/2/id", "2" }, { "track-list/2/type", "sub" }, { "track-list/2/title", "Signs & Songs" }, { "track-list/2/lang", "eng" }, { "track-list/2/codec", "ass" }, { "track-list/2/external", "yes" },
            };
            var t = MpvPlayer.ReadTracks(k => props.TryGetValue(k, out var v) ? v : null);
            Eq(3, t.Count, "reads the track list");
            Ok(t[1].Selected && t[1].Type == "audio" && Languages.TrackName(t[1]) == "Japanese", "audio track by language");
            Ok(t[2].IsAss && t[2].External && Languages.TrackName(t[2]) == "English, Signs & Songs", "subtitle track by language and title");
            Eq("ASS, file", Languages.TrackDetail(t[2]), "track detail");
            Eq(0, MpvPlayer.ReadTracks(k => null).Count, "no file = no tracks");
        }

        static void Gestures_()
        {
            var log = new List<string>();
            bool drag = false;
            var g = new VideoGestures
            {
                Click = () => log.Add("click"), DoubleClick = () => log.Add("double"), BoostStart = () => log.Add("2x"), BoostEnd = () => log.Add("1x"),
                Drag = () => log.Add("drag"), CanDrag = () => drag,
            };
            string Take() { var r = string.Join(",", log); log.Clear(); return r; }
            var p = new Point(100, 100);
            g.LeftDown(0, p, 1); g.LeftUp(80); g.Tick(100);
            Eq("", Take(), "a click waits a moment for a possible second one");
            g.Tick(80 + VideoGestures.ClickDelayMs);
            Eq("click", Take(), "single click");
            g.LeftDown(1000, p, 1); g.LeftUp(1050); g.LeftDown(1150, p, 2); g.LeftUp(1200); g.Tick(3000);
            Eq("double", Take(), "quick double click: fullscreen only, no pause");
            g.LeftDown(5000, p, 1); g.LeftUp(5050); g.Tick(5300); g.LeftDown(5400, p, 2); g.LeftUp(5450); g.Tick(6000);
            Eq("click,click,double", Take(), "slow double click: the pause is taken back");
            g.LeftDown(7000, p, 1); g.Tick(7000 + VideoGestures.HoldMs - 10);
            Eq("", Take(), "short press is not a hold");
            g.Tick(7000 + VideoGestures.HoldMs);
            Eq("2x", Take(), "holding gives 2x");
            g.LeftUp(9000); g.Tick(9500);
            Eq("1x", Take(), "release snaps back, no click");
            g.SideDown(); g.SideDown(); g.Tick(20000); g.SideUp(); g.SideUp();
            Eq("2x,1x", Take(), "side button: 2x until release");
            g.LeftDown(30000, p, 1); g.Tick(31000); g.Cancel(); g.Cancel();
            Eq("2x,1x", Take(), "losing the mouse never leaves it at 2x");
            g.HoldEnabled = false;
            g.LeftDown(40000, p, 1); g.Tick(41000); g.LeftUp(41500); g.Tick(42000); g.SideDown(); g.SideUp();
            Eq("click", Take(), "hold off: a long press is a click, side buttons do nothing");
            g.HoldEnabled = true;
            g.LeftDown(50000, p, 1); g.Move(50050, new Point(150, 100)); g.Tick(51000);
            Eq("2x", Take(), "full window: moving while holding still gives 2x");
            g.LeftUp(51100); Take();
            drag = true;
            g.LeftDown(60000, p, 1); g.Move(60050, new Point(102, 101)); g.Move(60100, new Point(150, 100)); g.LeftUp(60200); g.Tick(61000);
            Eq("drag", Take(), "mini-player: dragging moves the window, no click");
        }

        static void SpeedBoost_()
        {
            var p = new FakePlayer();
            var b = new SpeedBoost();
            Ok(!b.Begin(p), "nothing to speed up with no video");
            p.State.Path = "a.mkv"; p.State.Idle = false; p.State.Paused = false; p.State.Speed = 1.25;
            Ok(b.Begin(p) && p.Get("speed") == "2", "2x");
            Ok(!b.Begin(p), "no double start");
            b.End();
            Eq("1.25", p.Get("speed"), "back to the speed from before");
            Ok(p.Get("pause") == null, "playing video stays playing");
            p.State.Paused = true; p.State.Speed = 1;
            b.Begin(p);
            Eq("no", p.Get("pause"), "a paused video plays while held");
            b.End();
            Ok(p.Get("pause") == "yes" && p.Get("speed") == "1", "and pauses again on release");
        }

        static void PopupMenu_()
        {
            int picked = 0, flips = 0; bool on = false; double v = 5; int steps = 0;
            var rows = new List<PopupItem>
            {
                PopupItem.Header("Head"),
                new PopupItem { Text = "One", Click = () => picked = 1 },
                PopupItem.Line(),
                PopupItem.Switch("Flip", () => on, () => { on = !on; flips++; }),
                PopupItem.Stepper("Sync", () => steps.ToString(), "-", "+", () => steps--, () => steps++, () => steps = 0, () => steps != 0),
                PopupItem.Slider("Size", 0, 10, 1, () => v, x => v = x, () => v.ToString()),
                PopupItem.Swatches("Colour", Subtitles.TextColors, () => Color.White, c => { }),
                PopupItem.Note("A longer note that should wrap onto a second line in a narrow popup like this one."),
            };
            using (var m = new PopupMenu(1f, rows, 20, 260))
            {
                Eq(8, m.ItemsForTest.Count, "all rows");
                Ok(!rows[0].Focusable && !rows[2].Focusable && !rows[7].Focusable && rows[4].Focusable, "headers, lines and notes can't be picked");
                int bottom = 0; bool stacked = true;
                for (int i = 0; i < rows.Count; i++) { var r = m.RowRectForTest(i); if (r.Top < bottom) stacked = false; bottom = r.Bottom; }
                Ok(stacked && bottom <= m.Height, "rows stack without overlap and fit");
                m.ActivateForTest(3); m.ActivateForTest(3); m.ActivateForTest(3);
                Ok(on && flips == 3 && !m.IsDisposed, "a switch flips and the popup stays");
                m.SetItems(new[] { PopupItem.Back("Back", () => picked = 9), new PopupItem { Text = "Two", Selected = true, KeepOpen = true, Click = () => picked = 2 } });
                Eq(2, m.ItemsForTest.Count, "pages swap in place");
                m.ActivateForTest(1);
                Ok(picked == 2 && !m.IsDisposed, "a keep-open row stays");
                m.ActivateForTest(0);
                Eq(9, picked, "back row");
            }
            var one = new PopupMenu(1f, new[] { new PopupItem { Text = "Close me", Click = () => picked = 5 } });
            one.ActivateForTest(0);
            Ok(picked == 5 && one.IsDisposed, "a plain row closes the popup, then runs");
            var many = Enumerable.Range(0, 400).Select(i => new PopupItem { Text = "Font " + i, Selected = i == 300 }).ToList();
            using (var m = new PopupMenu(1f, many, 10, 200))
                Ok(m.Height < 360 && m.ScrollValueForTest > 8000, "long lists scroll, opening on the picked row");
            using (var owner = new Control())
            {
                PopupMenu.RecordClosedForTest(owner, "speed", 1000);
                Ok(PopupMenu.ShouldSwallowTrigger(owner, "speed", 1100), "the click that closed a popup doesn't reopen it");
                Ok(!PopupMenu.ShouldSwallowTrigger(owner, "speed", 1150), "only once");
            }
        }

        static void Logo_()
        {
            using (var bmp = Logo.Render(64))
            {
                var corner = bmp.GetPixel(0, 0);
                var tile = bmp.GetPixel(10, 32);
                var glyph = bmp.GetPixel(23, 26);
                Ok(corner.A < 40, "rounded tile: corner transparent");
                Ok(tile.A > 250, "tile filled");
                Ok(glyph.R > 200 && glyph.G > 200, "cream glyph inside the triangle (" + glyph + ")");
            }
            foreach (LogoStyle style in Enum.GetValues(typeof(LogoStyle)))
            {
                var box = new RectangleF(0, 0, 100, 100);
                foreach (var part in Logo.Parts(style))
                    using (var path = Logo.Parse(part.Data, box))
                    {
                        var r = path.GetBounds();
                        Ok(r.Left >= 25 && r.Right <= 80 && r.Top >= 22 && r.Bottom <= 78, style + " stays inside the tile: " + r);
                    }
                var doc = new System.Xml.XmlDocument();
                doc.LoadXml(Logo.Svg(style));
                Ok(doc.GetElementsByTagName("path").Count == Logo.Parts(style).Length, style + " is a valid vector .svg");
                using (var tiny = Logo.Render(16, style)) Ok(tiny.Width == 16, style + " renders at 16 px");
            }
            Color blue = Theme.Accent;
            var before = Logo.TileA;
            Theme.SetAccent(Theme.Presets[8]);
            Ok(Logo.TileA != before, "the logo follows the accent");
            Theme.SetAccent(blue);
            string ico = Path.Combine(sandbox, "t.ico");
            Logo.WriteIco(ico, 16, 32, 256);
            using (var ic = new Icon(ico, 32, 32)) Eq(32, ic.Width, "ico readable");
        }
    }
}
