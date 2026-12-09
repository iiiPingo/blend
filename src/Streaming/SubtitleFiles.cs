using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // The subtitle files a source's page offered, downloaded once to %TEMP%\Blend\subs with the headers of the page that asked for them
    // (a caption host that checks the Referer or Origin answers a bare request with an error page), so mpv loads a plain local file.
    static class SubtitleFiles
    {
        const int MaxBytes = 2 * 1024 * 1024;
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(8) };

#pragma warning disable CS0649      // set only by the tests
        public static string DirOverride;                                                  // tests
        public static Func<string, IDictionary<string, string>, CancellationToken, Task<byte[]>> FetchOverride;     // tests: no network
#pragma warning restore CS0649
        // one folder per running Blend (windows of another Blend never clear this one's files); folders of Blends no longer running are removed
        public static string Dir => DirOverride ?? Path.Combine(Root, System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        static string Root => Path.Combine(Path.GetTempPath(), "Blend", "subs");

        static void RemoveLeftovers()
        {
            if (DirOverride != null) return;
            try
            {
                foreach (var d in Directory.GetDirectories(Root))
                {
                    if (!int.TryParse(Path.GetFileName(d), out int pid)) continue;
                    bool alive;
                    try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) alive = !p.HasExited; } catch { alive = false; }
                    if (!alive) { try { Directory.Delete(d, true); } catch { } }
                }
                foreach (var f in Directory.GetFiles(Root)) { try { File.Delete(f); } catch { } }      // the single shared folder of earlier builds
            }
            catch { }
        }

        // an answer that is a subtitle file, not nothing and not a web page (a block or an error page comes back as HTML)
        public static bool LooksLikeSubtitle(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes) return false;
            string head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (head.Length == 0) return false;
            return !(head.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase));
        }

        static string Extension(string url)
        {
            string path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : "";
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".srt" || ext == ".ass" || ext == ".vtt" ? ext : ".vtt";
        }

        // An online subtitle fetched for the stream that is playing: moved in with the stream's own files, so it is cleared
        // with them and never sits beside a video of the user's.
        public static string KeepForStream(string file)
        {
            string dir = Dir;
            Directory.CreateDirectory(dir);
            string kept = Path.Combine(dir, "online_" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(file).ToLowerInvariant());
            File.Move(file, kept);
            return kept;
        }

        // Clears the last episode's files, then downloads each subtitle. fallback: the video's own headers, for what a subtitle's request lacked.
        // Returns the ones that came back as real subtitle files, each with its LocalPath; an empty answer, a web page or an error is skipped.
        public static async Task<List<SourceSubtitle>> PrefetchAsync(IList<SourceSubtitle> subs, IDictionary<string, string> fallback, CancellationToken ct)
        {
            var kept = new List<SourceSubtitle>();
            if (subs == null || subs.Count == 0) return kept;
            string dir = Dir;
            RemoveLeftovers();
            try
            {
                Directory.CreateDirectory(dir);
                foreach (var old in Directory.GetFiles(dir)) { try { File.Delete(old); } catch { } }
            }
            catch (Exception ex) { Log.Note("Sources: no folder for subtitle files (" + ex.Message + ")"); return kept; }
            for (int i = 0; i < subs.Count; i++)
            {
                var sub = subs[i];
                try
                {
                    // A blob: track's text was read inside its frame: it is written as it is, and never asked for (a blob: address is no use outside the
                    // frame that made it).
                    if (sub.IsBlob)
                    {
                        if (sub.Content == null || !LooksLikeSubtitle(Encoding.UTF8.GetBytes(sub.Content)) || SourceClient.IsThumbnailVtt(sub.Content)) { Log.Note("Sources: left out a blob: subtitle with no usable text"); continue; }
                        string lang = new string((sub.Lang ?? "").Where(char.IsLetterOrDigit).ToArray());
                        string inline = Path.Combine(dir, (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "_" + (lang.Length > 0 ? lang : "und") + ".vtt");
                        File.WriteAllText(inline, sub.Content, new UTF8Encoding(false));
                        sub.LocalPath = inline;
                        kept.Add(sub);
                        continue;
                    }
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var key in new[] { "Referer", "Origin", "User-Agent" })
                    {
                        if (sub.Headers.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)) headers[key] = v;
                        else if (fallback != null && fallback.TryGetValue(key, out var fv) && !string.IsNullOrEmpty(fv)) headers[key] = fv;
                    }
                    byte[] bytes = FetchOverride != null ? await FetchOverride(sub.Url, headers, ct) : await GetAsync(sub.Url, headers, ct);
                    if (!LooksLikeSubtitle(bytes)) { Log.Note("Sources: skipped a subtitle that came back empty or as a web page"); continue; }
                    if (SourceClient.IsThumbnailVtt(Encoding.UTF8.GetString(bytes))) { Log.Note("Sources: skipped a seek-bar thumbnail file"); continue; }     // (nothing is written for it)
                    string path = Path.Combine(dir, (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + Extension(sub.Url));
                    File.WriteAllBytes(path, bytes);
                    sub.LocalPath = path;
                    kept.Add(sub);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Note("Sources: a subtitle could not be downloaded (" + ex.GetType().Name + ")"); }
            }
            return kept;
        }

        static async Task<byte[]> GetAsync(string url, IDictionary<string, string> headers, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                foreach (var kv in headers) { try { req.Headers.TryAddWithoutValidation(kv.Key, kv.Value); } catch { } }
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
