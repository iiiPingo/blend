using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum TrackerListStatus
    {
        Watching,
        PlanToWatch,
        OnHold,
        Completed,
        Dropped,
    }

    sealed class TrackerListEntry
    {
        public string Provider;          // "mal" or "anilist"
        public int Id;                   // MAL or AniList media ID
        public int? MalId;               // optional MAL ID (populated for AniList entries when available)
        public string TitleRomaji;
        public string TitleEnglish;
        public string PosterUrl;
        public string PosterFallbackUrl;
        public TrackerListStatus Status;
        public int WatchedEpisodes;
        public int TotalEpisodes;
        public bool IsRewatching;
        public string MediaType;
        public DateTime UpdatedUtc;

        public int NextEpisode =>
            (TotalEpisodes <= 0 || WatchedEpisodes < TotalEpisodes)
                ? Math.Max(1, WatchedEpisodes + 1)
                : 0;

        public string ProgressLabel =>
            Math.Max(0, WatchedEpisodes).ToString(CultureInfo.InvariantCulture) + " / " +
            (TotalEpisodes > 0 ? TotalEpisodes.ToString(CultureInfo.InvariantCulture) : "?");

        public string DisplayTitle =>
            !string.IsNullOrWhiteSpace(TitleRomaji) ? TitleRomaji.Trim() : (TitleEnglish ?? "").Trim();

        public bool HasDistinctEnglishTitle =>
            !string.IsNullOrWhiteSpace(TitleEnglish) &&
            !string.Equals(TitleEnglish.Trim(), (TitleRomaji ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        public string ExternalUrl =>
            string.Equals(Provider, "anilist", StringComparison.OrdinalIgnoreCase)
                ? "https://anilist.co/anime/" + Id.ToString(CultureInfo.InvariantCulture)
                : "https://myanimelist.net/anime/" + Id.ToString(CultureInfo.InvariantCulture);
    }

    sealed class TrackerListResult
    {
        public List<TrackerListEntry> Entries = new List<TrackerListEntry>();
        public string ErrorMessage;
        public bool AuthExpired;
        public bool FromCache;
    }

    // Fetches a user's anime list from MAL or AniList using the existing OAuth tokens in Trackers.cs.
    // Includes 5-minute in-memory caching, bounded poster thumbnail caching, and pure parsing/matching helpers.
    sealed class TrackerListClient : IDisposable
    {
        public const int MaxMalEntries = 500;
        const int MaxMalPages = 5;
        const int MaxPosterCache = 96;
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        const string MalListInitialUrl =
            "https://api.myanimelist.net/v2/users/@me/animelist?fields=list_status,num_episodes,alternative_titles,media_type&limit=100&sort=list_updated_at&nsfw=true";

        const string AniListViewerQuery = "query { Viewer { id } }";
        const string AniListCollectionQuery =
            "query ($userId: Int) { MediaListCollection(userId: $userId, type: ANIME) { lists { entries { status progress updatedAt media { id idMal episodes format title { romaji english } coverImage { large medium } } } } } }";

        // Episode matching patterns for Next-episode filtering without matching resolutions like 1080p or 080
        static readonly Regex RxSeasonEp = new Regex(
            @"(?:^|[\s._\-\[\(])S\d{1,2}\s*[.\-_]?\s*E0*(\d{1,3})(?:v\d)?(?=$|[\s._\-\]\(\)]|\.(?:mkv|mp4|avi|webm))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxExplicitEp = new Regex(
            @"(?:^|[\s._\-\[\(])(?:Episode|Ep\.?|E|#)\s*0*(\d{1,3})(?:v\d)?(?=$|[\s._\-\]\(\)]|\.(?:mkv|mp4|avi|webm))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxDashEp = new Regex(
            @"(?:[-–—]\s+)0*(\d{1,3})(?:v\d)?(?=$|[\s._\-\]\(\)]|\.(?:mkv|mp4|avi|webm))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxVersionedEp = new Regex(
            @"(?:^|[\s._\-\[\(])0*(\d{1,3})v\d(?=$|[\s._\-\]\(\)]|\.(?:mkv|mp4|avi|webm))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxEpRange = new Regex(
            @"(?:^|[\s._\-\[\(])(?:ep\.?\s*|e)?0*(\d{1,3})\s*[-~]\s*0*(\d{1,3})(?=$|[\s._\-\]\(\)v])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        sealed class CachedList
        {
            public DateTime FetchedUtc;
            public List<TrackerListEntry> Entries;
        }

        static readonly object sharedCacheGate = new object();
        static readonly Dictionary<string, CachedList> sharedCache = new Dictionary<string, CachedList>(StringComparer.OrdinalIgnoreCase);

        readonly object localCacheGate = new object();
        readonly Dictionary<string, CachedList> localCache = new Dictionary<string, CachedList>(StringComparer.OrdinalIgnoreCase);

        readonly object posterGate = new object();
        readonly Dictionary<string, Bitmap> posterCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> posterLru = new LinkedList<string>();
        readonly HashSet<string> failedPosters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly SemaphoreSlim posterSem = new SemaphoreSlim(4, 4);

        readonly HttpClient http;
        readonly MalTracker mal;
        readonly AniListTracker aniList;
        int cachedAniListUserId;
        string cachedAniListTokenHash;

        public Func<DateTime> UtcNow = () => DateTime.UtcNow;
        public Func<string, CancellationToken, Task<byte[]>> FetchBytesOverride { get; set; }
        public int PosterRetryDelayMs = 250;
        public bool UseSharedCache = true;

        public TrackerListClient(TokenVault vault, string malClientId = "")
            : this(
                new MalTracker { Vault = vault, ClientId = malClientId ?? "" },
                new AniListTracker { Vault = vault })
        {
        }

        public TrackerListClient(MalTracker malTracker, AniListTracker aniListTracker)
        {
            mal = malTracker;
            aniList = aniListTracker;
            try { if (ServicePointManager.DefaultConnectionLimit < 12) ServicePointManager.DefaultConnectionLimit = 12; } catch { }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AniSkipService.UserAgent);
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "image/jpeg, image/png, image/*;q=0.8");
        }

        public MalTracker Mal => mal;
        public AniListTracker AniList => aniList;
        public bool HasMal => mal != null && mal.Connected;
        public bool HasAniList => aniList != null && aniList.Connected;
        public bool HasAnyConnected => HasMal || HasAniList;
        public string DefaultProvider => HasMal ? "mal" : (HasAniList ? "anilist" : null);

        public static void ClearSharedCache()
        {
            lock (sharedCacheGate) sharedCache.Clear();
        }

        public static string StatusLabel(TrackerListStatus status)
        {
            switch (status)
            {
                case TrackerListStatus.Watching: return "Watching";
                case TrackerListStatus.PlanToWatch: return "Plan to Watch";
                case TrackerListStatus.OnHold: return "On Hold";
                case TrackerListStatus.Completed: return "Completed";
                case TrackerListStatus.Dropped: return "Dropped";
                default: return "Watching";
            }
        }

        public async Task<TrackerListResult> FetchListAsync(string provider, bool forceRefresh, CancellationToken ct)
        {
            string norm = string.Equals(provider, "anilist", StringComparison.OrdinalIgnoreCase) ? "anilist" : "mal";
            var tracker = norm == "anilist" ? (Tracker)aniList : mal;
            if (tracker == null || !tracker.Connected)
            {
                return new TrackerListResult
                {
                    ErrorMessage = "Reconnect your tracker in Settings",
                    AuthExpired = true,
                };
            }

            string cacheKey = BuildCacheKey(norm, tracker.Vault?.Get(norm)?.Access);
            if (!forceRefresh && TryGetCache(cacheKey, out var cached))
            {
                return new TrackerListResult { Entries = cached, FromCache = true };
            }

            try
            {
                List<TrackerListEntry> entries = norm == "anilist"
                    ? await FetchAniListAsync(ct).ConfigureAwait(false)
                    : await FetchMalAsync(ct).ConfigureAwait(false);

                SetCache(cacheKey, entries);
                return new TrackerListResult { Entries = entries };
            }
            catch (OperationCanceledException) { throw; }
            catch (TrackerAuthExpired)
            {
                return new TrackerListResult
                {
                    ErrorMessage = "Reconnect your tracker in Settings",
                    AuthExpired = true,
                };
            }
            catch (TrackerRateLimited)
            {
                return new TrackerListResult { ErrorMessage = "Could not load list" };
            }
            catch (TrackerOffline)
            {
                return new TrackerListResult { ErrorMessage = "Could not load list" };
            }
            catch (TimeoutException)
            {
                return new TrackerListResult { ErrorMessage = "Could not load list" };
            }
            catch (Exception)
            {
                // Privacy: never log anime list titles, usernames, or tracker tokens.
                return new TrackerListResult { ErrorMessage = "Could not load list" };
            }
        }

        Task<List<TrackerListEntry>> FetchMalAsync(CancellationToken ct) => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            mal.EnsureFreshToken();

            var all = new List<TrackerListEntry>();
            var seen = new HashSet<int>();
            string nextUrl = MalListInitialUrl;
            int pages = 0;

            while (!string.IsNullOrWhiteSpace(nextUrl) && pages < MaxMalPages && all.Count < MaxMalEntries)
            {
                ct.ThrowIfCancellationRequested();
                pages++;
                string json = mal.SendApi("GET", nextUrl);
                if (string.IsNullOrWhiteSpace(json)) break;

                var page = ParseMalListPage(json, out string following);
                for (int i = 0; i < page.Count && all.Count < MaxMalEntries; i++)
                {
                    if (page[i].Id > 0 && seen.Add(page[i].Id))
                        all.Add(page[i]);
                }

                if (string.IsNullOrWhiteSpace(following) || string.Equals(following, nextUrl, StringComparison.Ordinal))
                    break;
                nextUrl = following;
            }

            return all;
        }, ct);

        Task<List<TrackerListEntry>> FetchAniListAsync(CancellationToken ct) => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            string tokenHash = HashToken(aniList.Vault?.Get("anilist")?.Access);
            if (cachedAniListUserId <= 0 || !string.Equals(cachedAniListTokenHash, tokenHash, StringComparison.Ordinal))
            {
                string viewerJson = aniList.SendGql(AniListViewerQuery);
                int uid = ParseAniListViewerId(viewerJson);
                if (uid <= 0) throw new InvalidOperationException("AniList viewer id unavailable");
                cachedAniListUserId = uid;
                cachedAniListTokenHash = tokenHash;
            }

            ct.ThrowIfCancellationRequested();
            string json = aniList.SendGql(
                AniListCollectionQuery,
                "{\"userId\":" + cachedAniListUserId.ToString(CultureInfo.InvariantCulture) + "}");
            return ParseAniListCollection(json);
        }, ct);

        // ---------------------------------------------------------------- Pure parsing helpers (unit-tested)
        public static TrackerListStatus MapMalStatus(string status, bool isRewatching)
        {
            if (isRewatching) return TrackerListStatus.Watching;
            switch ((status ?? "").Trim().ToLowerInvariant())
            {
                case "watching": return TrackerListStatus.Watching;
                case "plan_to_watch": return TrackerListStatus.PlanToWatch;
                case "on_hold": return TrackerListStatus.OnHold;
                case "completed": return TrackerListStatus.Completed;
                case "dropped": return TrackerListStatus.Dropped;
                default: return TrackerListStatus.Watching;
            }
        }

        public static TrackerListStatus MapAniListStatus(string status, out bool isRewatching)
        {
            isRewatching = false;
            switch ((status ?? "").Trim().ToUpperInvariant())
            {
                case "REPEATING":
                    isRewatching = true;
                    return TrackerListStatus.Watching;
                case "CURRENT": return TrackerListStatus.Watching;
                case "PLANNING": return TrackerListStatus.PlanToWatch;
                case "PAUSED": return TrackerListStatus.OnHold;
                case "COMPLETED": return TrackerListStatus.Completed;
                case "DROPPED": return TrackerListStatus.Dropped;
                default: return TrackerListStatus.Watching;
            }
        }

        public static int ParseAniListViewerId(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            try
            {
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                var viewer = MiniJson.Obj(MiniJson.Obj(root, "data"), "Viewer");
                return (int)MiniJson.Num(viewer, "id");
            }
            catch { return 0; }
        }

        public static List<TrackerListEntry> ParseMalListPage(string json, out string nextUrl)
        {
            nextUrl = null;
            var result = new List<TrackerListEntry>();
            if (string.IsNullOrWhiteSpace(json)) return result;

            try
            {
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                if (root == null) return result;

                var paging = MiniJson.Obj(root, "paging");
                nextUrl = MiniJson.Str(paging, "next");

                var data = MiniJson.Arr(root, "data");
                if (data == null) return result;

                foreach (var itemObj in data)
                {
                    var item = itemObj as Dictionary<string, object>;
                    if (item == null) continue;

                    var node = MiniJson.Obj(item, "node");
                    var listStatus = MiniJson.Obj(item, "list_status");
                    if (node == null || listStatus == null) continue;

                    int id = (int)MiniJson.Num(node, "id");
                    if (id <= 0) continue;

                    string romaji = (MiniJson.Str(node, "title") ?? "").Trim();
                    var alt = MiniJson.Obj(node, "alternative_titles");
                    string english = (MiniJson.Str(alt, "en") ?? "").Trim();
                    if (english.Length == 0) english = null;

                    var pic = MiniJson.Obj(node, "main_picture");
                    string large = MiniJson.Str(pic, "large");
                    string medium = MiniJson.Str(pic, "medium");
                    string poster = !string.IsNullOrWhiteSpace(large) ? large : medium;
                    string fallback = (!string.IsNullOrWhiteSpace(large) && !string.IsNullOrWhiteSpace(medium) &&
                        !string.Equals(large, medium, StringComparison.OrdinalIgnoreCase)) ? medium : null;

                    bool isRewatching = ReadBool(listStatus, "is_rewatching");
                    string rawStatus = MiniJson.Str(listStatus, "status");
                    int watched = Math.Max(0, (int)MiniJson.Num(listStatus, "num_episodes_watched"));
                    int total = Math.Max(0, (int)MiniJson.Num(node, "num_episodes"));
                    string mediaType = MiniJson.Str(node, "media_type") ?? "";

                    DateTime updated = DateTime.MinValue;
                    string updatedRaw = MiniJson.Str(listStatus, "updated_at");
                    if (!string.IsNullOrWhiteSpace(updatedRaw) &&
                        DateTime.TryParse(updatedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedDt))
                    {
                        updated = parsedDt;
                    }

                    result.Add(new TrackerListEntry
                    {
                        Provider = "mal",
                        Id = id,
                        MalId = id,
                        TitleRomaji = romaji,
                        TitleEnglish = english,
                        PosterUrl = poster,
                        PosterFallbackUrl = fallback,
                        Status = MapMalStatus(rawStatus, isRewatching),
                        WatchedEpisodes = watched,
                        TotalEpisodes = total,
                        IsRewatching = isRewatching,
                        MediaType = mediaType,
                        UpdatedUtc = updated,
                    });
                }
            }
            catch
            {
                nextUrl = null;
                result.Clear();
            }

            return result;
        }

        public static List<TrackerListEntry> ParseAniListCollection(string json)
        {
            var byId = new Dictionary<int, TrackerListEntry>();
            if (string.IsNullOrWhiteSpace(json)) return new List<TrackerListEntry>();

            try
            {
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                var col = MiniJson.Obj(MiniJson.Obj(root, "data"), "MediaListCollection");
                var lists = MiniJson.Arr(col, "lists");
                if (lists == null) return new List<TrackerListEntry>();

                foreach (var listObj in lists)
                {
                    var listDict = listObj as Dictionary<string, object>;
                    var entries = MiniJson.Arr(listDict, "entries");
                    if (entries == null) continue;

                    foreach (var entryObj in entries)
                    {
                        var e = entryObj as Dictionary<string, object>;
                        if (e == null) continue;
                        var media = MiniJson.Obj(e, "media");
                        if (media == null) continue;

                        int id = (int)MiniJson.Num(media, "id");
                        if (id <= 0) continue;

                        int malIdRaw = (int)MiniJson.Num(media, "idMal");
                        int? malId = malIdRaw > 0 ? malIdRaw : (int?)null;

                        var title = MiniJson.Obj(media, "title");
                        string romaji = (MiniJson.Str(title, "romaji") ?? "").Trim();
                        string english = (MiniJson.Str(title, "english") ?? "").Trim();
                        if (english.Length == 0) english = null;
                        if (romaji.Length == 0 && english != null) romaji = english;

                        var cover = MiniJson.Obj(media, "coverImage");
                        string large = MiniJson.Str(cover, "large");
                        string medium = MiniJson.Str(cover, "medium");
                        string poster = !string.IsNullOrWhiteSpace(large) ? large : medium;
                        string fallback = (!string.IsNullOrWhiteSpace(large) && !string.IsNullOrWhiteSpace(medium) &&
                            !string.Equals(large, medium, StringComparison.OrdinalIgnoreCase)) ? medium : null;

                        var status = MapAniListStatus(MiniJson.Str(e, "status"), out bool rewatching);
                        int watched = Math.Max(0, (int)MiniJson.Num(e, "progress"));
                        int total = Math.Max(0, (int)MiniJson.Num(media, "episodes"));
                        string mediaType = MiniJson.Str(media, "format") ?? "";

                        long updatedUnix = (long)MiniJson.Num(e, "updatedAt");
                        DateTime updated = updatedUnix > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(updatedUnix).UtcDateTime
                            : DateTime.MinValue;

                        var parsed = new TrackerListEntry
                        {
                            Provider = "anilist",
                            Id = id,
                            MalId = malId,
                            TitleRomaji = romaji,
                            TitleEnglish = english,
                            PosterUrl = poster,
                            PosterFallbackUrl = fallback,
                            Status = status,
                            WatchedEpisodes = watched,
                            TotalEpisodes = total,
                            IsRewatching = rewatching,
                            MediaType = mediaType,
                            UpdatedUtc = updated,
                        };

                        if (!byId.TryGetValue(id, out var existing) || parsed.UpdatedUtc >= existing.UpdatedUtc)
                            byId[id] = parsed;
                    }
                }
            }
            catch
            {
                byId.Clear();
            }

            return byId.Values.ToList();
        }

        public static List<TrackerListEntry> FilterAndSort(IEnumerable<TrackerListEntry> entries, TrackerListStatus status, string searchQuery = null)
        {
            if (entries == null) return new List<TrackerListEntry>();
            string q = (searchQuery ?? "").Trim();
            IEnumerable<TrackerListEntry> filtered = entries.Where(e => e != null && e.Status == status);
            if (q.Length > 0)
            {
                filtered = filtered.Where(e =>
                    (!string.IsNullOrEmpty(e.TitleRomaji) && e.TitleRomaji.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(e.TitleEnglish) && e.TitleEnglish.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            return filtered
                .OrderByDescending(e => e.UpdatedUtc)
                .ThenBy(e => e.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static Dictionary<TrackerListStatus, int> CountByStatus(IEnumerable<TrackerListEntry> entries)
        {
            var counts = new Dictionary<TrackerListStatus, int>
            {
                [TrackerListStatus.Watching] = 0,
                [TrackerListStatus.PlanToWatch] = 0,
                [TrackerListStatus.OnHold] = 0,
                [TrackerListStatus.Completed] = 0,
                [TrackerListStatus.Dropped] = 0,
            };
            if (entries == null) return counts;
            foreach (var e in entries)
            {
                if (e != null && counts.ContainsKey(e.Status))
                    counts[e.Status]++;
            }
            return counts;
        }

        // Matches single-episode releases (- 08, E08, Ep 08, S02E08, 08v2) and episode-range batches containing nextEpisode,
        // while avoiding false positives like 1080p, 720p, or 080.
        public static bool MatchesNextEpisode(string releaseTitle, int nextEpisode)
        {
            if (string.IsNullOrWhiteSpace(releaseTitle) || nextEpisode <= 0) return false;

            foreach (Match m in RxSeasonEp.Matches(releaseTitle))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ep) && ep == nextEpisode)
                    return true;
            }

            foreach (Match m in RxExplicitEp.Matches(releaseTitle))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ep) && ep == nextEpisode)
                    return true;
            }

            foreach (Match m in RxDashEp.Matches(releaseTitle))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ep) && ep == nextEpisode)
                    return true;
            }

            foreach (Match m in RxVersionedEp.Matches(releaseTitle))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ep) && ep == nextEpisode)
                    return true;
            }

            foreach (Match m in RxEpRange.Matches(releaseTitle))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) &&
                    int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) &&
                    end > start && nextEpisode >= start && nextEpisode <= end)
                {
                    return true;
                }
            }

            return false;
        }

        // ---------------------------------------------------------------- Poster thumbnail cache
        // large = the sharper 360x540 copy the Downloads folder tiles use; it is cached apart from the 160x240 one
        public Bitmap GetCachedPoster(string url, bool large = false)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            lock (posterGate)
                return posterCache.TryGetValue(PosterKey(url, large), out var bmp) ? bmp : null;
        }

        static string PosterKey(string url, bool large) => large ? "large|" + url : url;

        public bool IsPosterFailed(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            lock (posterGate)
                return failedPosters.Contains(url);
        }

        public void ClearFailedPosters()
        {
            lock (posterGate)
                failedPosters.Clear();
        }

        public Task<Bitmap> FetchPosterAsync(TrackerListEntry entry, CancellationToken ct) =>
            entry == null ? Task.FromResult<Bitmap>(null) : FetchPosterAsync(entry.PosterUrl, entry.PosterFallbackUrl, ct);

        public Task<Bitmap> FetchPosterAsync(string url, CancellationToken ct) =>
            FetchPosterAsync(url, null, ct);

        public Task<Bitmap> FetchPosterAsync(string url, string fallbackUrl, CancellationToken ct) =>
            FetchPosterAsync(url, fallbackUrl, ct, false);

        public async Task<Bitmap> FetchPosterAsync(string url, string fallbackUrl, CancellationToken ct, bool large)
        {
            if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(fallbackUrl)) return null;
            string primary = !string.IsNullOrWhiteSpace(url) ? url.Trim() : fallbackUrl.Trim();
            string fallback = (!string.IsNullOrWhiteSpace(fallbackUrl) &&
                !string.Equals(primary, fallbackUrl.Trim(), StringComparison.OrdinalIgnoreCase))
                ? fallbackUrl.Trim() : null;

            var cached = GetCachedPoster(primary, large);
            if (cached != null) return cached;
            if (IsPosterFailed(primary)) return null;

            bool entered = false;
            try
            {
                await posterSem.WaitAsync(ct).ConfigureAwait(false);
                entered = true;
            }
            catch { return null; }

            try
            {
                cached = GetCachedPoster(primary, large);
                if (cached != null) return cached;
                if (ct.IsCancellationRequested) return null;

                Bitmap thumb = await DownloadAndDecodePosterAsync(primary, ct, large).ConfigureAwait(false);
                if (thumb == null && !ct.IsCancellationRequested && !string.IsNullOrEmpty(fallback))
                    thumb = await DownloadAndDecodePosterAsync(fallback, ct, large).ConfigureAwait(false);

                if (thumb == null)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        lock (posterGate) failedPosters.Add(primary);
                    }
                    return null;
                }

                lock (posterGate)
                {
                    failedPosters.Remove(primary);
                    string key = PosterKey(primary, large);
                    if (posterCache.TryGetValue(key, out var existing))
                    {
                        thumb.Dispose();
                        return existing;
                    }
                    posterCache[key] = thumb;
                    posterLru.AddLast(key);
                    while (posterLru.Count > MaxPosterCache)
                    {
                        string oldest = posterLru.First.Value;
                        posterLru.RemoveFirst();
                        if (posterCache.TryGetValue(oldest, out var oldBmp))
                        {
                            posterCache.Remove(oldest);
                            try { oldBmp.Dispose(); } catch { }
                        }
                    }
                }
                return thumb;
            }
            finally
            {
                if (entered)
                {
                    try { posterSem.Release(); } catch { }
                }
            }
        }

        async Task<Bitmap> DownloadAndDecodePosterAsync(string url, CancellationToken ct, bool large = false)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (ct.IsCancellationRequested) return null;
                byte[] data = null;
                bool transient = false;
                try
                {
                    if (FetchBytesOverride != null)
                    {
                        data = await FetchBytesOverride(url, ct).ConfigureAwait(false);
                        if (data == null || data.Length == 0) transient = true;
                    }
                    else
                    {
                        using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            reqCts.CancelAfter(8000);
                            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                            {
                                req.Headers.TryAddWithoutValidation("Accept", "image/jpeg, image/png, image/*;q=0.8");
                                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, reqCts.Token).ConfigureAwait(false))
                                {
                                    int code = (int)resp.StatusCode;
                                    if (code == 429 || code >= 500)
                                    {
                                        transient = true;
                                    }
                                    else if (resp.IsSuccessStatusCode)
                                    {
                                        using (var net = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                        using (var ms = new MemoryStream())
                                        {
                                            await net.CopyToAsync(ms, 16384, reqCts.Token).ConfigureAwait(false);
                                            data = ms.ToArray();
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch (OperationCanceledException)
                {
                    transient = true;
                }
                catch (TimeoutException)
                {
                    transient = true;
                }
                catch (HttpRequestException)
                {
                    transient = true;
                }
                catch
                {
                    return null;
                }

                if (data != null && data.Length > 0 && !ct.IsCancellationRequested)
                {
                    var bmp = DecodePosterThumb(data, large);
                    if (bmp != null) return bmp;
                    return null; // Undecodable format (e.g. WebP) won't succeed on retry; let caller try fallback URL
                }

                if (!transient || attempt == 1 || ct.IsCancellationRequested) return null;
                try
                {
                    if (PosterRetryDelayMs > 0)
                        await Task.Delay(PosterRetryDelayMs, ct).ConfigureAwait(false);
                }
                catch { return null; }
            }
            return null;
        }

        static Bitmap DecodePosterThumb(byte[] data, bool large = false)
        {
            Bitmap thumb = null;
            try
            {
                using (var ms = new MemoryStream(data, writable: false))
                using (var raw = new Bitmap(ms))
                {
                    if (raw.Width <= 0 || raw.Height <= 0) return null;
                    int tw = large ? 360 : 160, th = large ? 540 : 240;
                    thumb = new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        // Center-crop to crisp 2:3 aspect ratio
                        float srcAspect = (float)raw.Width / Math.Max(1, raw.Height);
                        float dstAspect = (float)tw / th;
                        RectangleF srcRect;
                        if (srcAspect > dstAspect)
                        {
                            float cropW = raw.Height * dstAspect;
                            srcRect = new RectangleF((raw.Width - cropW) / 2f, 0, cropW, raw.Height);
                        }
                        else
                        {
                            float cropH = raw.Width / dstAspect;
                            srcRect = new RectangleF(0, (raw.Height - cropH) / 2f, raw.Width, cropH);
                        }
                        g.DrawImage(raw, new RectangleF(0, 0, tw, th), srcRect, GraphicsUnit.Pixel);
                    }
                    return thumb;
                }
            }
            catch
            {
                thumb?.Dispose();
                return null;
            }
        }

        // ---------------------------------------------------------------- Cache & helpers
        static bool ReadBool(Dictionary<string, object> o, string key)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return false;
            if (v is bool b) return b;
            return string.Equals(v as string, "true", StringComparison.OrdinalIgnoreCase);
        }

        static string HashToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(token));
                return BitConverter.ToString(bytes, 0, 8).Replace("-", "");
            }
        }

        static string BuildCacheKey(string provider, string token) => provider + ":" + HashToken(token);

        bool TryGetCache(string key, out List<TrackerListEntry> entries)
        {
            entries = null;
            var gate = UseSharedCache ? sharedCacheGate : localCacheGate;
            var dict = UseSharedCache ? sharedCache : localCache;
            lock (gate)
            {
                if (dict.TryGetValue(key, out var c) && UtcNow() - c.FetchedUtc < CacheTtl)
                {
                    entries = c.Entries.ToList();
                    return true;
                }
            }
            return false;
        }

        void SetCache(string key, List<TrackerListEntry> entries)
        {
            var gate = UseSharedCache ? sharedCacheGate : localCacheGate;
            var dict = UseSharedCache ? sharedCache : localCache;
            lock (gate)
            {
                dict[key] = new CachedList
                {
                    FetchedUtc = UtcNow(),
                    Entries = entries != null ? entries.ToList() : new List<TrackerListEntry>(),
                };
            }
        }

        public void Dispose()
        {
            try { http.Dispose(); } catch { }
            try { posterSem.Dispose(); } catch { }
            lock (posterGate)
            {
                foreach (var bmp in posterCache.Values)
                    try { bmp.Dispose(); } catch { }
                posterCache.Clear();
                posterLru.Clear();
                failedPosters.Clear();
            }
        }
    }
}
