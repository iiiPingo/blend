using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum DebridStatus { Ok, Uncached, InvalidApiKey, QuotaExceeded, NetworkError, Timeout, Error }

    sealed class DebridFile
    {
        public int Id;
        public string Path;
        public string FileName;
        public long SizeBytes;
        public int LinkIndex = -1;
    }

    sealed class DebridTorrent
    {
        public string Provider;
        public string TorrentId;
        public string Hash;
        public string Title;
        public bool IsCached;
        public string RawStatus;
        public List<DebridFile> VideoFiles = new List<DebridFile>();
        public List<DebridFile> SubtitleFiles = new List<DebridFile>();     // .ass .srt .vtt only, for the season-pack picker
        public List<string> Links = new List<string>();
        public int SelectedCount;      // Real-Debrid: how many files were selected, one link each

        // Real-Debrid links are matched to files by position, so a batch only trusts one when the counts agree
        public bool HasOwnLink(DebridFile file)
        {
            if (file == null) return false;
            if (!string.Equals(Provider, "realdebrid", StringComparison.OrdinalIgnoreCase)) return true;
            return file.LinkIndex >= 0 && file.LinkIndex < Links.Count && (SelectedCount <= 1 || Links.Count == SelectedCount);
        }

        // the same torrent with only these videos, so the queue lists just the chosen episodes
        public DebridTorrent Only(ICollection<int> videoIds) => new DebridTorrent
        {
            Provider = Provider,
            TorrentId = TorrentId,
            Hash = Hash,
            Title = Title,
            IsCached = IsCached,
            RawStatus = RawStatus,
            VideoFiles = VideoFiles.Where(f => videoIds.Contains(f.Id)).ToList(),
            SubtitleFiles = SubtitleFiles,
            Links = Links,
            SelectedCount = SelectedCount,
        };
    }

    sealed class DebridResult<T>
    {
        public DebridStatus Status;
        public T Value;
        public string Message;
        public bool IsOk => Status == DebridStatus.Ok;

        public static DebridResult<T> Ok(T value, string message = null) =>
            new DebridResult<T> { Status = DebridStatus.Ok, Value = value, Message = message };

        public static DebridResult<T> Fail(DebridStatus status, string message) =>
            new DebridResult<T> { Status = status, Message = message };
    }

    // Opt-in TorBox & Real-Debrid client for direct HTTPS playback (zero NuGet, never logs API keys).
    sealed class DebridClient : IDisposable
    {
        public const string TorBoxBaseUrl = "https://api.torbox.app/v1/api";
        public const string RealDebridBaseUrl = "https://api.real-debrid.com/rest/1.0";

        static readonly Regex RxBtih = new Regex(@"xt=urn:btih:([0-9a-fA-F]{40}|[A-Za-z2-7]{32})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        readonly HttpClient http;

        // Unit-test hook: (method, url, formFieldsOrNull) -> (statusCode, responseBody)
        public Func<string, string, Dictionary<string, string>, CancellationToken, Task<(int StatusCode, string Body)>> SendOverride = null;

        public DebridClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Blend/1.4");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        }

        public static string ProviderDisplayName(string provider)
        {
            string p = (provider ?? "").Trim().ToLowerInvariant();
            if (p == "torbox") return "TorBox";
            if (p == "realdebrid") return "Real-Debrid";
            return "None";
        }

        public static string ExtractInfoHashFromMagnet(string magnet)
        {
            if (string.IsNullOrWhiteSpace(magnet)) return "";
            var m = RxBtih.Match(magnet);
            return m.Success ? m.Groups[1].Value.Trim().ToLowerInvariant() : "";
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes <= 0) return "";
            if (bytes >= 1024L * 1024 * 1024)
                return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
            if (bytes >= 1024L * 1024)
                return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
            return Math.Max(1, bytes / 1024L).ToString(CultureInfo.InvariantCulture) + " KiB";
        }

        // ---------------------------------------------------------------- Pure JSON parsers (unit-tested)
        public static DebridResult<bool> ParseTorBoxUserCheck(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return statusCode >= 200 && statusCode < 300
                    ? DebridResult<bool>.Fail(DebridStatus.Error, "Unexpected response from TorBox")
                    : DebridResult<bool>.Fail(DebridStatus.NetworkError, "Network error");
            bool ok = ReadBool(root, "success");
            if (ok) return DebridResult<bool>.Ok(true, "Connected");
            string err = (MiniJson.Str(root, "error") ?? "").Trim();
            string detail = (MiniJson.Str(root, "detail") ?? "").Trim();
            if (err.IndexOf("AUTH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                detail.IndexOf("auth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                detail.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                detail.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0)
                return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");
            return DebridResult<bool>.Fail(DebridStatus.Error, detail.Length > 0 ? detail : "Invalid API key");
        }

        public static HashSet<string> ParseTorBoxCheckCached(string json)
        {
            var cached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null || !ReadBool(root, "success")) return cached;
            if (!root.TryGetValue("data", out var dataObj) || dataObj == null) return cached;

            if (dataObj is Dictionary<string, object> dict)
            {
                foreach (var kv in dict)
                {
                    if (kv.Value != null && !(kv.Value is bool b && !b))
                    {
                        string h = (kv.Key ?? "").Trim().ToLowerInvariant();
                        if (h.Length >= 16) cached.Add(h);
                    }
                }
            }
            else if (dataObj is List<object> arr)
            {
                foreach (var entry in arr)
                {
                    if (entry is Dictionary<string, object> o)
                    {
                        string h = (MiniJson.Str(o, "hash") ?? "").Trim().ToLowerInvariant();
                        if (h.Length >= 16) cached.Add(h);
                    }
                    else if (entry is string s && s.Trim().Length >= 16)
                    {
                        cached.Add(s.Trim().ToLowerInvariant());
                    }
                }
            }
            return cached;
        }

        public static DebridResult<(int TorrentId, string Hash)> ParseTorBoxCreateTorrent(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<(int, string)>.Fail(DebridStatus.InvalidApiKey, "Invalid TorBox API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return DebridResult<(int, string)>.Fail(DebridStatus.Error, "Unexpected response from TorBox");

            bool ok = ReadBool(root, "success");
            string err = (MiniJson.Str(root, "error") ?? "").Trim();
            string detail = (MiniJson.Str(root, "detail") ?? "").Trim();
            if (!ok)
            {
                if (err.IndexOf("LIMIT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    err.IndexOf("PLAN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    detail.IndexOf("limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    detail.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0)
                    return DebridResult<(int, string)>.Fail(DebridStatus.QuotaExceeded, detail.Length > 0 ? detail : "TorBox active limit reached");
                if (err.IndexOf("AUTH", StringComparison.OrdinalIgnoreCase) >= 0)
                    return DebridResult<(int, string)>.Fail(DebridStatus.InvalidApiKey, "Invalid TorBox API key");
                return DebridResult<(int, string)>.Fail(DebridStatus.Error, detail.Length > 0 ? detail : "TorBox could not add torrent");
            }

            var data = MiniJson.Obj(root, "data");
            if (data == null)
                return DebridResult<(int, string)>.Fail(DebridStatus.Error, "TorBox returned no torrent info");

            int id = ReadInt(data, "torrent_id", -1);
            if (id < 0) id = ReadInt(data, "id", -1);
            string hash = (MiniJson.Str(data, "hash") ?? "").Trim().ToLowerInvariant();
            if (id < 0)
                return DebridResult<(int, string)>.Fail(DebridStatus.Error, "TorBox returned no torrent ID");
            return DebridResult<(int, string)>.Ok((id, hash));
        }

        public static DebridResult<DebridTorrent> ParseTorBoxTorrentInfo(string json, int expectedId = -1)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null || !ReadBool(root, "success"))
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "Could not load TorBox torrent files");

            Dictionary<string, object> item = null;
            if (root.TryGetValue("data", out var dataObj))
            {
                if (dataObj is Dictionary<string, object> single)
                {
                    item = single;
                }
                else if (dataObj is List<object> arr)
                {
                    foreach (var entry in arr)
                    {
                        var o = entry as Dictionary<string, object>;
                        if (o == null) continue;
                        if (expectedId < 0 || ReadInt(o, "id", -1) == expectedId)
                        {
                            item = o;
                            break;
                        }
                    }
                    if (item == null && arr.Count > 0) item = arr[0] as Dictionary<string, object>;
                }
            }
            if (item == null)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "Torrent not found in TorBox");

            int id = ReadInt(item, "id", expectedId);
            string hash = (MiniJson.Str(item, "hash") ?? "").Trim().ToLowerInvariant();
            string name = (MiniJson.Str(item, "name") ?? "").Trim();
            string state = (MiniJson.Str(item, "download_state") ?? "").Trim().ToLowerInvariant();
            bool present = ReadBool(item, "download_present") || ReadBool(item, "download_finished") || ReadBool(item, "cached") ||
                           state == "cached" || state == "completed" || state == "uploading" || state == "seeding";

            var files = new List<DebridFile>();
            var subtitles = new List<DebridFile>();
            var filesArr = MiniJson.Arr(item, "files");
            if (filesArr != null)
            {
                foreach (var f in filesArr)
                {
                    var fo = f as Dictionary<string, object>;
                    if (fo == null) continue;
                    int fid = ReadInt(fo, "id", -1);
                    string fpath = (MiniJson.Str(fo, "name") ?? MiniJson.Str(fo, "short_name") ?? "").Trim();
                    string shortName = (MiniJson.Str(fo, "short_name") ?? "").Trim();
                    string fileName = shortName.Length > 0 ? shortName : Path.GetFileName(fpath.Replace('\\', '/'));
                    long size = ReadLong(fo, "size", 0);
                    bool isSubtitle = BatchPlan.IsSubtitle(fileName);
                    if (fid < 0 || string.IsNullOrWhiteSpace(fileName) || !(isSubtitle || FolderList.IsVideo(fileName))) continue;
                    (isSubtitle ? subtitles : files).Add(new DebridFile
                    {
                        Id = fid,
                        Path = fpath,
                        FileName = fileName,
                        SizeBytes = Math.Max(0, size),
                    });
                }
            }
            files.Sort((a, b) => FolderList.Compare(a.FileName, b.FileName));

            return DebridResult<DebridTorrent>.Ok(new DebridTorrent
            {
                Provider = "torbox",
                TorrentId = id.ToString(CultureInfo.InvariantCulture),
                Hash = hash,
                Title = name,
                IsCached = present,
                RawStatus = state,
                VideoFiles = files,
                SubtitleFiles = subtitles,
            });
        }

        public static DebridResult<string> ParseTorBoxRequestDl(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<string>.Fail(DebridStatus.InvalidApiKey, "Invalid TorBox API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return DebridResult<string>.Fail(DebridStatus.Error, "Unexpected response from TorBox");
            if (!ReadBool(root, "success"))
            {
                string detail = (MiniJson.Str(root, "detail") ?? MiniJson.Str(root, "error") ?? "").Trim();
                if (detail.IndexOf("limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    detail.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0)
                    return DebridResult<string>.Fail(DebridStatus.QuotaExceeded, detail);
                return DebridResult<string>.Fail(DebridStatus.Error, detail.Length > 0 ? detail : "Could not get TorBox download link");
            }
            string url = (MiniJson.Str(root, "data") ?? "").Trim();
            if (!IsHttpUrl(url))
                return DebridResult<string>.Fail(DebridStatus.Error, "TorBox returned an invalid stream URL");
            return DebridResult<string>.Ok(url);
        }

        public static DebridResult<bool> ParseRdUserCheck(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return statusCode >= 200 && statusCode < 300
                    ? DebridResult<bool>.Fail(DebridStatus.Error, "Unexpected response from Real-Debrid")
                    : DebridResult<bool>.Fail(DebridStatus.NetworkError, "Network error");
            if (!string.IsNullOrEmpty(MiniJson.Str(root, "error")))
                return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");
            if (ReadInt(root, "id", 0) > 0 || !string.IsNullOrEmpty(MiniJson.Str(root, "username")))
                return DebridResult<bool>.Ok(true, "Connected");
            return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");
        }

        public static DebridResult<string> ParseRdAddMagnet(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<string>.Fail(DebridStatus.InvalidApiKey, "Invalid Real-Debrid API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return DebridResult<string>.Fail(DebridStatus.Error, "Unexpected response from Real-Debrid");
            string err = (MiniJson.Str(root, "error") ?? "").Trim();
            if (err.Length > 0)
                return MapRdError<string>(err, ReadInt(root, "error_code", 0));
            string id = (MiniJson.Str(root, "id") ?? "").Trim();
            if (id.Length == 0)
                return DebridResult<string>.Fail(DebridStatus.Error, "Real-Debrid returned no torrent ID");
            return DebridResult<string>.Ok(id);
        }

        public static DebridResult<DebridTorrent> ParseRdTorrentInfo(string json, int statusCode = 200)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.InvalidApiKey, "Invalid Real-Debrid API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "Unexpected response from Real-Debrid");
            string err = (MiniJson.Str(root, "error") ?? "").Trim();
            if (err.Length > 0)
                return MapRdError<DebridTorrent>(err, ReadInt(root, "error_code", 0));

            string id = (MiniJson.Str(root, "id") ?? "").Trim();
            string filename = (MiniJson.Str(root, "filename") ?? "").Trim();
            string hash = (MiniJson.Str(root, "hash") ?? "").Trim().ToLowerInvariant();
            string status = (MiniJson.Str(root, "status") ?? "").Trim().ToLowerInvariant();

            var links = new List<string>();
            var linksArr = MiniJson.Arr(root, "links");
            if (linksArr != null)
            {
                foreach (var l in linksArr)
                {
                    string ls = (l as string)?.Trim();
                    if (!string.IsNullOrEmpty(ls)) links.Add(ls);
                }
            }

            var files = new List<DebridFile>();
            var subtitles = new List<DebridFile>();
            var filesArr = MiniJson.Arr(root, "files");
            int selectedOrd = 0;
            if (filesArr != null)
            {
                foreach (var f in filesArr)
                {
                    var fo = f as Dictionary<string, object>;
                    if (fo == null) continue;
                    int fid = ReadInt(fo, "id", -1);
                    string fpath = (MiniJson.Str(fo, "path") ?? "").Trim();
                    long bytes = ReadLong(fo, "bytes", 0);
                    bool selected = ReadInt(fo, "selected", 0) == 1;
                    int linkIdx = selected ? selectedOrd++ : -1;
                    string fileName = Path.GetFileName(fpath.Replace('\\', '/'));
                    bool isSubtitle = BatchPlan.IsSubtitle(fileName);
                    if (fid < 0 || string.IsNullOrWhiteSpace(fileName) || !(isSubtitle || FolderList.IsVideo(fileName))) continue;
                    (isSubtitle ? subtitles : files).Add(new DebridFile
                    {
                        Id = fid,
                        Path = fpath,
                        FileName = fileName,
                        SizeBytes = Math.Max(0, bytes),
                        LinkIndex = linkIdx,
                    });
                }
            }
            files.Sort((a, b) => FolderList.Compare(a.FileName, b.FileName));

            return DebridResult<DebridTorrent>.Ok(new DebridTorrent
            {
                Provider = "realdebrid",
                TorrentId = id,
                Hash = hash,
                Title = filename,
                IsCached = status == "downloaded" && links.Count > 0,
                RawStatus = status,
                VideoFiles = files,
                SubtitleFiles = subtitles,
                Links = links,
                SelectedCount = selectedOrd,
            });
        }

        public static DebridResult<string> ParseRdUnrestrict(string json, int statusCode)
        {
            if (statusCode == 401 || statusCode == 403)
                return DebridResult<string>.Fail(DebridStatus.InvalidApiKey, "Invalid Real-Debrid API key");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return DebridResult<string>.Fail(DebridStatus.Error, "Unexpected response from Real-Debrid");
            string err = (MiniJson.Str(root, "error") ?? "").Trim();
            if (err.Length > 0)
                return MapRdError<string>(err, ReadInt(root, "error_code", 0));
            string url = (MiniJson.Str(root, "download") ?? "").Trim();
            if (!IsHttpUrl(url))
                return DebridResult<string>.Fail(DebridStatus.Error, "Real-Debrid returned an invalid stream URL");
            return DebridResult<string>.Ok(url);
        }

        static DebridResult<T> MapRdError<T>(string err, int code)
        {
            if (code == 8 || err.IndexOf("bad_token", StringComparison.OrdinalIgnoreCase) >= 0)
                return DebridResult<T>.Fail(DebridStatus.InvalidApiKey, "Invalid Real-Debrid API key");
            if (code == 9 || code == 21 || code == 23 || code == 34 ||
                err.IndexOf("permission_denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                err.IndexOf("traffic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                err.IndexOf("active_limit", StringComparison.OrdinalIgnoreCase) >= 0)
                return DebridResult<T>.Fail(DebridStatus.QuotaExceeded, "Real-Debrid account limit or premium required");
            return DebridResult<T>.Fail(DebridStatus.Error, "Real-Debrid error: " + err.Replace('_', ' '));
        }

        // ---------------------------------------------------------------- Network operations
        async Task<(int StatusCode, string Body)> SendAsync(string method, string url, string apiKey, Dictionary<string, string> formFields, CancellationToken ct, int timeoutMs = 12000)
        {
            if (SendOverride != null)
                return await SendOverride(method, url, formFields, ct).ConfigureAwait(false);

            using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                reqCts.CancelAfter(timeoutMs);
                using (var req = new HttpRequestMessage(new HttpMethod(method), url))
                {
                    if (!string.IsNullOrWhiteSpace(apiKey))
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                    if (formFields != null)
                        req.Content = new FormUrlEncodedContent(formFields);

                    using (var resp = await http.SendAsync(req, reqCts.Token).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return ((int)resp.StatusCode, body ?? "");
                    }
                }
            }
        }

        async Task<(int StatusCode, string Body)> SendTorrentFileAsync(string provider, string url, string apiKey, string filePath, CancellationToken ct)
        {
            if (SendOverride != null)
                return await SendOverride("POST", url, new Dictionary<string, string> { ["file"] = Path.GetFileName(filePath) }, ct).ConfigureAwait(false);

            byte[] data = File.ReadAllBytes(filePath);
            using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                reqCts.CancelAfter(15000);
                if (string.Equals(provider, "realdebrid", StringComparison.OrdinalIgnoreCase))
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Put, url))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                        req.Content = new ByteArrayContent(data);
                        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-bittorrent");
                        using (var resp = await http.SendAsync(req, reqCts.Token).ConfigureAwait(false))
                            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
                else
                {
                    using (var form = new MultipartFormDataContent())
                    using (var fc = new ByteArrayContent(data))
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                        fc.Headers.ContentType = new MediaTypeHeaderValue("application/x-bittorrent");
                        form.Add(fc, "file", Path.GetFileName(filePath));
                        req.Content = form;
                        using (var resp = await http.SendAsync(req, reqCts.Token).ConfigureAwait(false))
                            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
            }
        }

        public async Task<DebridResult<bool>> TestConnectionAsync(string provider, string apiKey, CancellationToken ct)
        {
            string p = (provider ?? "").Trim().ToLowerInvariant();
            string key = (apiKey ?? "").Trim();
            if (p != "torbox" && p != "realdebrid")
                return DebridResult<bool>.Fail(DebridStatus.Error, "Select a Debrid provider first");
            if (key.Length == 0)
                return DebridResult<bool>.Fail(DebridStatus.InvalidApiKey, "Invalid API key");

            try
            {
                if (p == "torbox")
                {
                    var res = await SendAsync("GET", TorBoxBaseUrl + "/user/me?settings=false", key, null, ct, 9000).ConfigureAwait(false);
                    return ParseTorBoxUserCheck(res.Body, res.StatusCode);
                }
                else
                {
                    var res = await SendAsync("GET", RealDebridBaseUrl + "/user", key, null, ct, 9000).ConfigureAwait(false);
                    return ParseRdUserCheck(res.Body, res.StatusCode);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return DebridResult<bool>.Fail(DebridStatus.Timeout, "Network error");
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return DebridResult<bool>.Fail(DebridStatus.NetworkError, "Network error");
            }
        }

        public async Task<HashSet<string>> CheckTorBoxCachedAsync(string apiKey, IEnumerable<string> infoHashes, CancellationToken ct)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string key = (apiKey ?? "").Trim();
            if (key.Length == 0 || infoHashes == null) return result;

            var hashes = infoHashes
                .Select(h => (h ?? "").Trim().ToLowerInvariant())
                .Where(h => h.Length >= 16)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (hashes.Count == 0) return result;

            const int chunkSize = 40;
            for (int i = 0; i < hashes.Count; i += chunkSize)
            {
                ct.ThrowIfCancellationRequested();
                var batch = hashes.Skip(i).Take(chunkSize).ToList();
                string url = TorBoxBaseUrl + "/torrents/checkcached?hash=" + Uri.EscapeDataString(string.Join(",", batch)) + "&format=object&list_files=false";
                try
                {
                    var res = await SendAsync("GET", url, key, null, ct, 8000).ConfigureAwait(false);
                    if (res.StatusCode >= 200 && res.StatusCode < 300)
                    {
                        foreach (var h in ParseTorBoxCheckCached(res.Body))
                            result.Add(h);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            return result;
        }

        public async Task<DebridResult<DebridTorrent>> ResolveTorrentAsync(string provider, string apiKey, string magnetOrPath, CancellationToken ct)
        {
            string p = (provider ?? "").Trim().ToLowerInvariant();
            string key = (apiKey ?? "").Trim();
            if ((p != "torbox" && p != "realdebrid") || key.Length == 0)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.InvalidApiKey, "Debrid is not configured");
            if (string.IsNullOrWhiteSpace(magnetOrPath))
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "Empty torrent link");

            try
            {
                if (p == "torbox")
                    return await ResolveTorBoxTorrentAsync(key, magnetOrPath.Trim(), ct).ConfigureAwait(false);
                return await ResolveRdTorrentAsync(key, magnetOrPath.Trim(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Timeout, ProviderDisplayName(p) + " timed out");
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return DebridResult<DebridTorrent>.Fail(DebridStatus.NetworkError, "Could not reach " + ProviderDisplayName(p));
            }
        }

        async Task<DebridResult<DebridTorrent>> ResolveTorBoxTorrentAsync(string key, string magnetOrPath, CancellationToken ct)
        {
            (int StatusCode, string Body) createRes;
            if (TorrEngine.IsTorrentFile(magnetOrPath) && File.Exists(magnetOrPath.Trim('"')))
            {
                createRes = await SendTorrentFileAsync("torbox", TorBoxBaseUrl + "/torrents/createtorrent", key, magnetOrPath.Trim('"'), ct).ConfigureAwait(false);
            }
            else
            {
                createRes = await SendAsync("POST", TorBoxBaseUrl + "/torrents/createtorrent", key,
                    new Dictionary<string, string> { ["magnet"] = magnetOrPath }, ct, 12000).ConfigureAwait(false);
            }

            var created = ParseTorBoxCreateTorrent(createRes.Body, createRes.StatusCode);
            if (!created.IsOk)
                return DebridResult<DebridTorrent>.Fail(created.Status, created.Message);

            var listRes = await SendAsync("GET",
                TorBoxBaseUrl + "/torrents/mylist?id=" + created.Value.TorrentId.ToString(CultureInfo.InvariantCulture) + "&bypass_cache=true",
                key, null, ct, 12000).ConfigureAwait(false);
            var info = ParseTorBoxTorrentInfo(listRes.Body, created.Value.TorrentId);
            if (!info.IsOk) return info;
            if (!info.Value.IsCached)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Uncached, "Not cached on TorBox yet");
            if (info.Value.VideoFiles.Count == 0)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "No playable video files found");
            return info;
        }

        async Task<DebridResult<DebridTorrent>> ResolveRdTorrentAsync(string key, string magnetOrPath, CancellationToken ct)
        {
            (int StatusCode, string Body) addRes;
            if (TorrEngine.IsTorrentFile(magnetOrPath) && File.Exists(magnetOrPath.Trim('"')))
            {
                addRes = await SendTorrentFileAsync("realdebrid", RealDebridBaseUrl + "/torrents/addTorrent", key, magnetOrPath.Trim('"'), ct).ConfigureAwait(false);
            }
            else
            {
                addRes = await SendAsync("POST", RealDebridBaseUrl + "/torrents/addMagnet", key,
                    new Dictionary<string, string> { ["magnet"] = magnetOrPath }, ct, 12000).ConfigureAwait(false);
            }

            var added = ParseRdAddMagnet(addRes.Body, addRes.StatusCode);
            if (!added.IsOk)
                return DebridResult<DebridTorrent>.Fail(added.Status, added.Message);

            string id = added.Value;
            var infoRes = await SendAsync("GET", RealDebridBaseUrl + "/torrents/info/" + Uri.EscapeDataString(id), key, null, ct, 12000).ConfigureAwait(false);
            var info = ParseRdTorrentInfo(infoRes.Body, infoRes.StatusCode);
            if (!info.IsOk) return info;

            if (info.Value.RawStatus == "waiting_files_selection")
            {
                string fileIds = info.Value.VideoFiles.Count > 0
                    ? string.Join(",", info.Value.VideoFiles.Concat(info.Value.SubtitleFiles).OrderBy(f => f.Id).Select(f => f.Id.ToString(CultureInfo.InvariantCulture)))
                    : "all";
                var selRes = await SendAsync("POST", RealDebridBaseUrl + "/torrents/selectFiles/" + Uri.EscapeDataString(id), key,
                    new Dictionary<string, string> { ["files"] = fileIds }, ct, 12000).ConfigureAwait(false);
                if (selRes.StatusCode == 401 || selRes.StatusCode == 403)
                    return DebridResult<DebridTorrent>.Fail(DebridStatus.InvalidApiKey, "Invalid Real-Debrid API key");
                if (selRes.StatusCode >= 400)
                    return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "Real-Debrid could not select torrent files");

                infoRes = await SendAsync("GET", RealDebridBaseUrl + "/torrents/info/" + Uri.EscapeDataString(id), key, null, ct, 12000).ConfigureAwait(false);
                info = ParseRdTorrentInfo(infoRes.Body, infoRes.StatusCode);
                if (!info.IsOk) return info;
            }

            if (!info.Value.IsCached)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Uncached, "Not cached on Real-Debrid yet");
            if (info.Value.VideoFiles.Count == 0)
                return DebridResult<DebridTorrent>.Fail(DebridStatus.Error, "No playable video files found");
            return info;
        }

        public async Task<DebridResult<string>> ResolveFileLinkAsync(string provider, string apiKey, DebridTorrent torrent, DebridFile file, CancellationToken ct)
        {
            string p = (provider ?? "").Trim().ToLowerInvariant();
            string key = (apiKey ?? "").Trim();
            if (torrent == null || file == null || key.Length == 0)
                return DebridResult<string>.Fail(DebridStatus.Error, "Missing file info");

            try
            {
                if (p == "torbox")
                {
                    string url = TorBoxBaseUrl + "/torrents/requestdl?token=" + Uri.EscapeDataString(key) +
                                 "&torrent_id=" + Uri.EscapeDataString(torrent.TorrentId ?? "") +
                                 "&file_id=" + file.Id.ToString(CultureInfo.InvariantCulture) + "&zip_link=false";
                    var res = await SendAsync("GET", url, key, null, ct, 12000).ConfigureAwait(false);
                    return ParseTorBoxRequestDl(res.Body, res.StatusCode);
                }
                else
                {
                    string rdLink = null;
                    if (file.LinkIndex >= 0 && file.LinkIndex < torrent.Links.Count)
                        rdLink = torrent.Links[file.LinkIndex];
                    else if (torrent.Links.Count == 1)
                        rdLink = torrent.Links[0];
                    else if (torrent.Links.Count > 0)
                        rdLink = torrent.Links[0];

                    if (string.IsNullOrWhiteSpace(rdLink))
                        return DebridResult<string>.Fail(DebridStatus.Uncached, "Not cached on Real-Debrid yet");

                    var res = await SendAsync("POST", RealDebridBaseUrl + "/unrestrict/link", key,
                        new Dictionary<string, string> { ["link"] = rdLink }, ct, 12000).ConfigureAwait(false);
                    return ParseRdUnrestrict(res.Body, res.StatusCode);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return DebridResult<string>.Fail(DebridStatus.Timeout, ProviderDisplayName(p) + " timed out");
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return DebridResult<string>.Fail(DebridStatus.NetworkError, "Could not reach " + ProviderDisplayName(p));
            }
        }

        static bool IsHttpUrl(string s) =>
            !string.IsNullOrWhiteSpace(s) &&
            (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        static bool ReadBool(Dictionary<string, object> o, string key)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return false;
            if (v is bool b) return b;
            if (v is double d) return Math.Abs(d) > 1e-9;
            if (v is string s) return string.Equals(s.Trim(), "true", StringComparison.OrdinalIgnoreCase) || s.Trim() == "1";
            return false;
        }

        static int ReadInt(Dictionary<string, object> o, string key, int fallback)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return fallback;
            if (v is double d) return (int)Math.Round(d);
            if (v is string s && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
            return fallback;
        }

        static long ReadLong(Dictionary<string, object> o, string key, long fallback)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return fallback;
            if (v is double d) return (long)Math.Round(d);
            if (v is string s && long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) return n;
            return fallback;
        }

        public void Dispose()
        {
            try { http.Dispose(); } catch { }
        }
    }
}
