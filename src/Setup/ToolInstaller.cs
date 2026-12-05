using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class SetupProgress
    {
        public string Text;          // "Getting the player" ...
        public double Fraction = -1; // 0..1, or -1 when unknown
        public long Bytes, Total;
    }

    // Downloads what Blend needs on first use into %APPDATA%\Blend\tools: libmpv-2.dll, the Anime4K shaders,
    // and ffmpeg.exe only if Pour's copy (or one on PATH) isn't there. Nothing is ever half-installed:
    // downloads go to .part files and only finished, checked files are moved into place.
    sealed class ToolInstaller
    {
        public readonly string Dir;
        // tests: replace the network (url, destination file) and the archive tool
        public Func<string, string, CancellationToken, Task> DownloadOverride = null;
        public Func<string, Task<string>> FetchTextOverride = null;
        public int[] RetryDelaysMs = { 1500, 4000 };

        public ToolInstaller(string dir) { Dir = dir; }

        public string MpvPath => Path.Combine(Dir, "libmpv-2.dll");
        public string ShaderDir => Path.Combine(Dir, "anime4k");
        public bool MpvReady => File.Exists(MpvPath) && new FileInfo(MpvPath).Length > 1024 * 1024;
        public bool ShadersReady => Anime4K.Ready(ShaderDir);
        public bool PlayerReady => MpvReady && ShadersReady;

        public async Task EnsurePlayerAsync(Action<SetupProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Dir);
            if (!MpvReady)
                await Retry(async () =>
                {
                    progress(new SetupProgress { Text = "Finding the latest player engine" });
                    string json = await FetchText(GitHubRelease.MpvApi);
                    string url = GitHubRelease.Pick(json, GitHubRelease.MpvAsset) ?? throw new InvalidOperationException("no libmpv build in the latest release");
                    string archive = Path.Combine(Dir, "libmpv.7z");
                    try
                    {
                        await Download(url, archive, "Getting the player engine", progress, ct);
                        progress(new SetupProgress { Text = "Unpacking the player engine" });
                        await Task.Run(() => ExtractFiles(archive, Dir, new[] { "libmpv-2.dll" }), ct);
                    }
                    finally { TryDelete(archive); }
                    if (!MpvReady) throw new InvalidOperationException("couldn't unpack libmpv");
                }, ct);
            if (!ShadersReady)
                await Retry(async () =>
                {
                    string zip = Path.Combine(Dir, "anime4k.zip");
                    try
                    {
                        await Download(GitHubRelease.Anime4KZip, zip, "Getting Anime4K shaders", progress, ct);
                        progress(new SetupProgress { Text = "Unpacking Anime4K shaders" });
                        await Task.Run(() => ExtractFiles(zip, ShaderDir, Anime4K.Required), ct);
                    }
                    finally { TryDelete(zip); }
                    if (!ShadersReady) throw new InvalidOperationException("couldn't unpack the Anime4K shaders");
                }, ct);
            progress(new SetupProgress { Text = "Ready", Fraction = 1 });
        }

        // ---------------------------------------------------------------- ffmpeg + ffprobe (black-bar detection, probing, export)
        public static string PourFfmpeg => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "bin", "ffmpeg.exe");
        public static string PourFfprobe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "bin", "ffprobe.exe");
        public string OwnFfmpeg => Path.Combine(Dir, "ffmpeg.exe");
        public string OwnFfprobe => Path.Combine(Dir, "ffprobe.exe");
        public const string TorrServerUrl = "https://github.com/YouROK/TorrServer/releases/latest/download/TorrServer-windows-amd64.exe";
        public string TorrServerPath => Path.Combine(Dir, "torrserver.exe");
        public bool TorrServerReady => File.Exists(TorrServerPath) && new FileInfo(TorrServerPath).Length > 1024 * 1024;

        public async Task<string> EnsureTorrServerAsync(Action<SetupProgress> progress, CancellationToken ct)
        {
            if (TorrServerReady) return TorrServerPath;
            Directory.CreateDirectory(Dir);
            var report = progress ?? (_ => { });
            await Retry(async () =>
            {
                await Download(TorrServerUrl, TorrServerPath, "Getting streaming engine", report, ct);
                if (!TorrServerReady) throw new InvalidOperationException("streaming engine download looks incomplete");
            }, ct);
            report(new SetupProgress { Text = "Streaming engine ready", Fraction = 1 });
            return TorrServerPath;
        }

        public bool RemoveTorrServer()
        {
            TryDelete(TorrServerPath);
            TryDelete(TorrServerPath + ".part");
            return !File.Exists(TorrServerPath);
        }

        public string FindFfmpeg() => FindTool("ffmpeg.exe", OwnFfmpeg, PourFfmpeg);

        public string FindFfprobe(string nearFfmpeg = null)
        {
            if (!string.IsNullOrEmpty(nearFfmpeg))
            {
                try { string sibling = Path.Combine(Path.GetDirectoryName(nearFfmpeg), "ffprobe.exe"); if (File.Exists(sibling)) return sibling; } catch { }
            }
            return FindTool("ffprobe.exe", OwnFfprobe, PourFfprobe);
        }

        static string FindTool(string exeName, string own, string pour)
        {
            if (File.Exists(own)) return own;
            if (File.Exists(pour)) return pour;
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { string f = Path.Combine(d.Trim().Trim('"'), exeName); if (d.Trim().Length > 0 && File.Exists(f)) return f; } catch { }
            }
            return null;
        }

        public async Task<string> EnsureFfmpegAsync(Action<SetupProgress> progress, CancellationToken ct)
        {
            string found = FindFfmpeg();
            if (found != null) return found;
            await DownloadFfmpegArchiveAsync(new[] { "ffmpeg.exe" }, new[] { "ffprobe.exe" }, progress, ct);
            if (!File.Exists(OwnFfmpeg)) throw new InvalidOperationException("couldn't unpack ffmpeg");
            return OwnFfmpeg;
        }

        public async Task<string> EnsureFfprobeAsync(Action<SetupProgress> progress, CancellationToken ct)
        {
            string found = FindFfprobe(FindFfmpeg());
            if (found != null) return found;
            await DownloadFfmpegArchiveAsync(new[] { "ffprobe.exe" }, File.Exists(OwnFfmpeg) ? null : new[] { "ffmpeg.exe" }, progress, ct);
            return FindFfprobe(FindFfmpeg());
        }

        async Task DownloadFfmpegArchiveAsync(string[] wanted, string[] optional, Action<SetupProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Dir);
            await Retry(async () =>
            {
                string zip = Path.Combine(Dir, "ffmpeg.zip");
                try
                {
                    await Download(GitHubRelease.FfmpegZip, zip, "Getting ffmpeg", progress, ct);
                    progress(new SetupProgress { Text = "Unpacking ffmpeg" });
                    await Task.Run(() => ExtractFiles(zip, Dir, wanted, optional), ct);
                }
                finally { TryDelete(zip); }
            }, ct);
        }

        // ---------------------------------------------------------------- plumbing
        async Task Retry(Func<Task> work, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try { await work(); return; }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (attempt < RetryDelaysMs.Length)
                {
                    Log.Note("setup try " + (attempt + 1) + " failed: " + ex.Message);
                    await Task.Delay(RetryDelaysMs[attempt], ct);
                }
            }
        }

        static ToolInstaller()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        static string Agent => "Blend/" + typeof(ToolInstaller).Assembly.GetName().Version.ToString(3);

        async Task<string> FetchText(string url)
        {
            if (FetchTextOverride != null) return await FetchTextOverride(url);
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = Agent;
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                return await wc.DownloadStringTaskAsync(new Uri(url));
            }
        }

        async Task Download(string url, string dest, string label, Action<SetupProgress> progress, CancellationToken ct)
        {
            string tmp = dest + ".part";
            TryDelete(tmp);
            if (DownloadOverride != null) await DownloadOverride(url, tmp, ct);
            else
                using (var wc = new WebClient())
                using (ct.Register(() => { try { wc.CancelAsync(); } catch { } }))
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = Agent;
                    wc.DownloadProgressChanged += (s, e) => progress(new SetupProgress
                    {
                        Text = label,
                        Bytes = e.BytesReceived,
                        Total = e.TotalBytesToReceive,
                        Fraction = e.TotalBytesToReceive > 0 ? e.BytesReceived / (double)e.TotalBytesToReceive : -1,
                    });
                    progress(new SetupProgress { Text = label, Fraction = 0 });
                    try { await wc.DownloadFileTaskAsync(new Uri(url), tmp); }
                    catch (WebException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                }
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(tmp) || new FileInfo(tmp).Length == 0) throw new IOException("the download came back empty");
            TryDelete(dest);
            File.Move(tmp, dest);
        }

        // unpack with Windows' tar.exe (reads zip and 7z), PowerShell Expand-Archive as a zip fallback,
        // then move just the wanted files (found anywhere inside) into place
        public static void ExtractFiles(string archive, string destDir, string[] wanted, string[] optional = null)
        {
            string tmp = Path.Combine(Path.GetDirectoryName(archive), "unpack-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(tmp);
                string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
                if (File.Exists(tar)) Run(tar, "-xf \"" + archive + "\" -C \"" + tmp + "\"");
                if (!wanted.All(w => FindIn(tmp, w) != null) && archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath '" + archive.Replace("'", "''") +
                        "' -DestinationPath '" + tmp.Replace("'", "''") + "' -Force\"");
                var found = wanted.Select(w => FindIn(tmp, w)).ToArray();
                if (found.Any(f => f == null)) throw new IOException("the download was missing " + wanted[Array.IndexOf(found, null)]);
                Directory.CreateDirectory(destDir);
                for (int i = 0; i < wanted.Length; i++)
                {
                    string target = Path.Combine(destDir, wanted[i]);
                    TryDelete(target);
                    File.Move(found[i], target);
                }
                if (optional != null)
                    foreach (var opt in optional)
                    {
                        var src = FindIn(tmp, opt);
                        if (src == null) continue;
                        string target = Path.Combine(destDir, opt);
                        TryDelete(target);
                        File.Move(src, target);
                    }
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static string FindIn(string dir, string name)
        {
            try { return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault(); } catch { return null; }
        }

        static void Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            using (var p = Process.Start(psi))
                if (!p.WaitForExit(300000)) { try { p.Kill(); } catch { } }
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
    }
}
