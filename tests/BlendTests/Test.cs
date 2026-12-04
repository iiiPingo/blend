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
    // BlendTests.exe render DIR draw the bar, setup card, toast and settings offscreen in Dark and OLED
    // BlendTests.exe icon FILE  write the multi-size app icon
    // Run it through DeskRun.exe so nothing can ever appear on the main desktop.
    static class Test
    {
        static int pass, fail;
        static StreamWriter outFile;
        static string sandbox;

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
                Run("BottomBar", BottomBar_);
                Run("Logo", Logo_);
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

        static void BottomBar_()
        {
            Eq("0:00", BottomBar.Time(0), "time 0");
            Eq("1:05", BottomBar.Time(65.9), "time m:ss");
            Eq("1:02:03", BottomBar.Time(3723), "time h:mm:ss");
            using (var b = new BottomBar(1f) { Width = 900, HasFile = true })
            {
                var h = b.Hits;
                foreach (var k in new[] { "play", "mute", "volume", "time", "anime4k", "compare", "bars", "copy", "settings", "seek" })
                    Ok(h.ContainsKey(k), "bar has " + k);
                var keys = h.Keys.Where(k => k != "seek").ToList();
                bool overlap = false;
                for (int i = 0; i < keys.Count; i++) for (int j = i + 1; j < keys.Count; j++) if (h[keys[i]].IntersectsWith(h[keys[j]])) overlap = true;
                Ok(!overlap, "no two controls overlap at 900 px");
                Ok(h["settings"].Right <= 900 && h["play"].X >= 0, "everything inside the bar");
                Ok(!h.ContainsKey("open"), "no Open button while playing");
                b.HasFile = false;
                Ok(b.Hits.ContainsKey("open"), "Open button with no video");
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
            string ico = Path.Combine(sandbox, "t.ico");
            Logo.WriteIco(ico, 16, 32, 256);
            using (var ic = new Icon(ico, 32, 32)) Eq(32, ic.Width, "ico readable");
        }

        // ---------------------------------------------------------------- offscreen pictures
        static void Render(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(mode);
                string t = Theme.ModeName(mode);
                Snap(new BottomBar(1.25f) { Width = 1100, HasFile = true, Paused = false, Position = 754, Duration = 1440, Volume = 120, Anime4K = Anime4KMode.HQ, Chapters = new List<double> { 90, 600, 1300 } }, dir, t + "-bar-hq.png");
                Snap(new BottomBar(1.25f) { Width = 1100, HasFile = true, Position = 30, Duration = 1440, Anime4K = Anime4KMode.Balanced, Comparing = true, BlackBars = true }, dir, t + "-bar-compare.png");
                Snap(new BottomBar(1.25f) { Width = 800, HasFile = false }, dir, t + "-bar-empty.png");
                var sv = new SetupView(1.25f) { Size = new Size(700, 420) };
                sv.Show(new SetupProgress { Text = "Getting the player engine", Fraction = 0.42, Bytes = 13 * 1048576, Total = 31 * 1048576 });
                Snap(sv, dir, t + "-setup.png");
                var sf = new SetupView(1.25f) { Size = new Size(700, 420) };
                sf.Fail("Couldn't download what Blend needs (The remote name could not be resolved). Check your connection and try again.");
                Snap(sf, dir, t + "-setup-error.png");
                var toast = new Toast(1.25f);
                toast.Prepare("Upscaled frame copied");
                Snap(toast, dir, t + "-toast.png");
                bool reg = mode == ThemeMode.Oled;
                Snap(new SettingsForm(1.25f, () => reg, on => { }), dir, t + "-settings.png");
                var logo = new Bitmap(256, 256);
                using (var g = Graphics.FromImage(logo)) { g.Clear(Theme.Bg); Logo.Draw(g, new RectangleF(16, 16, 224, 224)); }
                logo.Save(Path.Combine(dir, t + "-logo.png"), ImageFormat.Png);
            }
            Say("rendered into " + dir);
        }

        // every child needs a handle or DrawToBitmap skips it (nothing is shown)
        static void Handles(Control c) { var h = c.Handle; foreach (Control k in c.Controls) Handles(k); }

        // DrawToBitmap without ever showing a window
        static void Snap(Control c, string dir, string name)
        {
            using (c)
            {
                if (c is Form f) { f.ShowInTaskbar = false; f.Opacity = 0; }
                Handles(c);
                using (var bmp = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c.Height)))
                {
                    c.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(Path.Combine(dir, name), ImageFormat.Png);
                }
            }
        }
    }
}
