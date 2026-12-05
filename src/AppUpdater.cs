using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class ReleaseInfo
    {
        public string TagName;
        public string VersionText;
        public string HtmlUrl;
        public string ZipUrl;
        public string AssetName;
    }

    // Manual-only GitHub release checker & safe self-updater.
    // Never runs automatically on startup or in the background; never touches %APPDATA%\Blend.
    static class AppUpdater
    {
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/iiiPingo/blend/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/iiiPingo/blend/releases";

        public static Func<string, CancellationToken, Task<string>> FetchJsonOverride = null;

        public static string GetCurrentExePath()
        {
            try
            {
                string p = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(p)) return Path.GetFullPath(p);
            }
            catch { }
            return System.Windows.Forms.Application.ExecutablePath;
        }

        public static void CleanupOldExe(string currentExePath = null)
        {
            try
            {
                string exe = string.IsNullOrWhiteSpace(currentExePath) ? GetCurrentExePath() : currentExePath;
                if (string.IsNullOrWhiteSpace(exe)) return;
                string oldExe = exe + ".old.exe";
                if (File.Exists(oldExe))
                {
                    try { File.Delete(oldExe); } catch { }
                }
                string oldCfg = exe + ".old.config";
                if (File.Exists(oldCfg))
                {
                    try { File.Delete(oldCfg); } catch { }
                }
            }
            catch { }
        }

        // Pure version comparison: handles v1.2.0 vs 1.2.0.0, 1.2.0-beta vs v1.2.0, 1.2.1, etc.
        public static bool IsNewer(string currentVersion, string latestTag)
        {
            if (!TryParseVersion(currentVersion, out var curNums, out bool curPre, out string curPreTag)) return false;
            if (!TryParseVersion(latestTag, out var latNums, out bool latPre, out string latPreTag)) return false;

            for (int i = 0; i < 4; i++)
            {
                if (latNums[i] != curNums[i]) return latNums[i] > curNums[i];
            }

            // Blend's releases are tagged with the plain number (v1.4.0) while the exe says 1.4.0-beta: that is the same build.
            // Any other prerelease (rc and so on) is older than the plain release of the same number.
            if (curPre && !latPre) return !curPreTag.Equals("beta", StringComparison.OrdinalIgnoreCase);
            if (!curPre && latPre) return false;
            if (curPre && latPre) return string.Compare(latPreTag, curPreTag, StringComparison.OrdinalIgnoreCase) > 0;
            return false;
        }

        static bool TryParseVersion(string raw, out int[] parts, out bool isPrerelease, out string preTag)
        {
            parts = new int[4];
            isPrerelease = false;
            preTag = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1).Trim();
            if (s.Length == 0) return false;

            int plus = s.IndexOf('+');
            if (plus >= 0) s = s.Substring(0, plus);

            int dash = s.IndexOf('-');
            if (dash >= 0)
            {
                isPrerelease = true;
                preTag = s.Substring(dash + 1).Trim();
                s = s.Substring(0, dash).Trim();
            }

            string[] segs = s.Split('.');
            if (segs.Length == 0 || segs.Length > 4) return false;
            for (int i = 0; i < segs.Length; i++)
            {
                if (!int.TryParse(segs[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 0)
                    return false;
                parts[i] = n;
            }
            return true;
        }

        public static string CleanTagVersion(string tag)
        {
            string s = (tag ?? "").Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1).Trim();
            return s;
        }

        public static ReleaseInfo ParseLatestRelease(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return null;
            string tag = (MiniJson.Str(root, "tag_name") ?? "").Trim();
            if (string.IsNullOrEmpty(tag)) return null;

            string htmlUrl = (MiniJson.Str(root, "html_url") ?? "").Trim();
            if (string.IsNullOrEmpty(htmlUrl)) htmlUrl = ReleasesPageUrl;

            string zipUrl = null;
            string assetName = null;
            var assets = MiniJson.Arr(root, "assets");
            if (assets != null)
            {
                foreach (var item in assets)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    string name = (MiniJson.Str(d, "name") ?? "").Trim();
                    string dl = (MiniJson.Str(d, "browser_download_url") ?? "").Trim();
                    if (name.StartsWith("Blend-", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(dl))
                    {
                        assetName = name;
                        zipUrl = dl;
                        break;
                    }
                }
            }

            return new ReleaseInfo
            {
                TagName = tag,
                VersionText = CleanTagVersion(tag),
                HtmlUrl = htmlUrl,
                ZipUrl = zipUrl,
                AssetName = assetName,
            };
        }

        public static async Task<ReleaseInfo> CheckLatestAsync(string currentVersion, CancellationToken ct = default)
        {
            string json;
            if (FetchJsonOverride != null)
            {
                json = await FetchJsonOverride(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            }
            else
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) })
                {
                    string ver = string.IsNullOrWhiteSpace(currentVersion) ? "1.2.0" : currentVersion.Trim();
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Blend/" + ver);
                    http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using (var resp = await http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }

            var info = ParseLatestRelease(json);
            if (info == null)
                throw new InvalidOperationException("Could not read release info.");
            return info;
        }

        public static (string ExePath, string ConfigPath) ExtractReleaseZip(string zipPath, string extractDir)
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                throw new FileNotFoundException("Update zip not found.", zipPath);

            Directory.CreateDirectory(extractDir);
            string exeOut = null;
            string cfgOut = null;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (entry.Name.Equals("Blend.exe", StringComparison.OrdinalIgnoreCase) && exeOut == null)
                    {
                        exeOut = Path.Combine(extractDir, "Blend.exe");
                        entry.ExtractToFile(exeOut, overwrite: true);
                    }
                    else if (entry.Name.Equals("Blend.exe.config", StringComparison.OrdinalIgnoreCase) && cfgOut == null)
                    {
                        cfgOut = Path.Combine(extractDir, "Blend.exe.config");
                        entry.ExtractToFile(cfgOut, overwrite: true);
                    }
                }
            }

            if (string.IsNullOrEmpty(exeOut) || !File.Exists(exeOut) || new FileInfo(exeOut).Length <= 0)
                throw new InvalidOperationException("Update zip did not contain a valid Blend.exe.");

            return (exeOut, cfgOut);
        }

        public static void SwapExecutableAndLaunch(string currentExePath, string newExePath, string newConfigPath = null, Func<string, bool> launchExe = null)
        {
            if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
                throw new FileNotFoundException("Current executable not found.", currentExePath);
            if (string.IsNullOrWhiteSpace(newExePath) || !File.Exists(newExePath) || new FileInfo(newExePath).Length <= 0)
                throw new InvalidOperationException("Extracted executable is missing or empty.");

            string oldExe = currentExePath + ".old.exe";
            string cfgPath = currentExePath + ".config";
            string oldCfg = currentExePath + ".old.config";
            bool movedExe = false;
            bool movedCfg = false;
            bool wroteCfg = false;

            try
            {
                if (File.Exists(oldExe)) File.Delete(oldExe);
                File.Move(currentExePath, oldExe);
                movedExe = true;

                File.Copy(newExePath, currentExePath, overwrite: true);

                if (!string.IsNullOrEmpty(newConfigPath) && File.Exists(newConfigPath))
                {
                    if (File.Exists(oldCfg)) File.Delete(oldCfg);
                    if (File.Exists(cfgPath))
                    {
                        File.Move(cfgPath, oldCfg);
                        movedCfg = true;
                    }
                    File.Copy(newConfigPath, cfgPath, overwrite: true);
                    wroteCfg = true;
                }

                Func<string, bool> starter = launchExe ?? DefaultLaunch;
                if (!starter(currentExePath))
                    throw new InvalidOperationException("Could not start the updated Blend executable.");
            }
            catch
            {
                // Roll back cleanly so the user is never left without a working exe
                if (wroteCfg)
                {
                    try { if (File.Exists(cfgPath)) File.Delete(cfgPath); } catch { }
                }
                if (movedCfg && File.Exists(oldCfg))
                {
                    try { File.Move(oldCfg, cfgPath); } catch { }
                }
                if (movedExe && File.Exists(oldExe))
                {
                    try { if (File.Exists(currentExePath)) File.Delete(currentExePath); } catch { }
                    try { File.Move(oldExe, currentExePath); } catch { }
                }
                throw;
            }
        }

        static bool DefaultLaunch(string exePath)
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            };
            var p = Process.Start(psi);
            return p != null;
        }

        public static async Task DownloadAndApplyAsync(string zipUrl, string currentVersion, Action<int> onProgress, Action beforeSwap = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(zipUrl))
                throw new ArgumentException("Missing update download URL.", nameof(zipUrl));

            string workDir = Path.Combine(Path.GetTempPath(), "Blend", "update");
            Directory.CreateDirectory(workDir);
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string zipPath = Path.Combine(workDir, "Blend-" + id + ".zip");
            string extractDir = Path.Combine(workDir, "extract-" + id);

            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
                {
                    string ver = string.IsNullOrWhiteSpace(currentVersion) ? "1.2.0" : currentVersion.Trim();
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Blend/" + ver);
                    using (var resp = await http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        long? total = resp.Content.Headers.ContentLength;
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            byte[] buf = new byte[81920];
                            long readTotal = 0;
                            int lastPct = -1;
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                readTotal += n;
                                if (total.HasValue && total.Value > 0)
                                {
                                    int pct = Math.Max(0, Math.Min(100, (int)Math.Round(readTotal * 100.0 / total.Value)));
                                    if (pct != lastPct) { lastPct = pct; onProgress?.Invoke(pct); }
                                }
                            }
                        }
                    }
                }
                onProgress?.Invoke(100);
                ct.ThrowIfCancellationRequested();

                var extracted = ExtractReleaseZip(zipPath, extractDir);
                beforeSwap?.Invoke();
                SwapExecutableAndLaunch(GetCurrentExePath(), extracted.ExePath, extracted.ConfigPath);
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
            }
        }
    }
}
