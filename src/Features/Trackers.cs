using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // What a list has for one anime. Status uses Blend's words: watching, completed, planning, paused, dropped, rewatching.
    sealed class ListEntry
    {
        public int Progress;
        public string Status;
        public int EntryId;      // AniList's list entry id (to remove an entry Blend added)
        public bool IsRewatching;
    }

    enum MalStartPromptKind
    {
        None,
        SetRewatching,
        SetWatching,
        AddWatching,
    }

    sealed class MalStartPrompt
    {
        public int MalId;
        public string AnimeName;
        public MalStartPromptKind Kind;
        public ListEntry Current;

        public string TargetStatus => Kind == MalStartPromptKind.SetRewatching ? "rewatching" : "watching";
        public int TargetProgress => Current?.Progress ?? 0;

        public string Message
        {
            get
            {
                string title = ShortTitle(AnimeName);
                switch (Kind)
                {
                    case MalStartPromptKind.SetRewatching: return title + " is Completed on MAL";
                    case MalStartPromptKind.SetWatching: return title + " is Plan to Watch on MAL";
                    case MalStartPromptKind.AddWatching: return title + " isn't on your MAL list";
                    default: return "";
                }
            }
        }

        public string ActionLabel
        {
            get
            {
                switch (Kind)
                {
                    case MalStartPromptKind.SetRewatching: return "Set to Rewatching";
                    case MalStartPromptKind.SetWatching: return "Set to Watching";
                    case MalStartPromptKind.AddWatching: return "Add to Watching";
                    default: return null;
                }
            }
        }

        public string SuccessMessage
        {
            get
            {
                string title = ShortTitle(AnimeName);
                switch (Kind)
                {
                    case MalStartPromptKind.SetRewatching: return "MAL: " + title + " set to Rewatching";
                    case MalStartPromptKind.SetWatching: return "MAL: " + title + " set to Watching";
                    case MalStartPromptKind.AddWatching: return "MAL: " + title + " added to Watching";
                    default: return "";
                }
            }
        }

        static string ShortTitle(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "This anime";
            return name.Length > 34 ? name.Substring(0, 33).TrimEnd() + "\u2026" : name;
        }
    }

    sealed class TrackerOffline : Exception { public TrackerOffline(string m) : base(m) { } }
    sealed class TrackerAuthExpired : InvalidOperationException { public TrackerAuthExpired(string m) : base(m) { } }
    sealed class TrackerRateLimited : InvalidOperationException { public TrackerRateLimited(string m) : base(m) { } }

    sealed class TrackerToken { public string Access, Refresh; public long ExpiresUtc; }

    // Tokens in %APPDATA%\Blend\trackers.dat, encrypted with DPAPI for this Windows user only
    sealed class TokenVault
    {
        readonly string path;
        readonly Dictionary<string, TrackerToken> tokens = new Dictionary<string, TrackerToken>(StringComparer.OrdinalIgnoreCase);
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Blend.Trackers.v1");

        public TokenVault(string file)
        {
            path = file;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                string text = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser));
                foreach (var line in text.Split('\n'))
                {
                    var p = line.TrimEnd('\r').Split('\t');
                    if (p.Length >= 4 && p[1].Length > 0)
                        tokens[p[0]] = new TrackerToken { Access = p[1], Refresh = p[2], ExpiresUtc = long.TryParse(p[3], out long e) ? e : 0 };
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public TrackerToken Get(string site) { lock (tokens) return tokens.TryGetValue(site, out var t) ? t : null; }

        public void Set(string site, TrackerToken t)
        {
            lock (tokens)
            {
                if (t == null) tokens.Remove(site); else tokens[site] = t;
                try
                {
                    var sb = new StringBuilder();
                    foreach (var kv in tokens) sb.Append(kv.Key).Append('\t').Append(kv.Value.Access).Append('\t').Append(kv.Value.Refresh ?? "").Append('\t').Append(kv.Value.ExpiresUtc.ToString(CultureInfo.InvariantCulture)).Append('\n');
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (tokens.Count == 0) { File.Delete(path); return; }
                    File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(sb.ToString()), Entropy, DataProtectionScope.CurrentUser));
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
        }
    }

    // One tracker site. Get returns null when the anime isn't on the list; network trouble throws TrackerOffline.
    abstract class Tracker
    {
        public abstract string Site { get; }          // anilist, mal
        public abstract string Name { get; }          // AniList, MAL
        public TokenVault Vault;
        public Func<string, string, string, string, string> Http { get; set; }   // test seam: (method, url, body, auth) -> response, null = offline
        public bool Connected => Vault?.Get(Site) != null;
        public abstract int MediaId(JikanCandidate a);
        public abstract Task<ListEntry> GetAsync(int mediaId, CancellationToken ct);
        public abstract Task<ListEntry> SetAsync(int mediaId, int progress, string status, CancellationToken ct);
        public abstract Task RemoveAsync(int mediaId, ListEntry added, CancellationToken ct);

        internal string SendApi(string method, string url, string body = null, string contentType = null, bool auth = true, string token = null) =>
            Send(method, url, body, contentType, auth, token);

        // malClientId: read-only requests with no sign-in (a public list) identify the app by its Client ID header instead.
        // The test seam sees it as "X-MAL-CLIENT-ID <id>" in place of the bearer token.
        protected string Send(string method, string url, string body, string contentType, bool auth = true, string token = null, string malClientId = null)
        {
            string bearer = token ?? (auth ? Vault?.Get(Site)?.Access : null);
            if (Http != null) return Http(method, url, body, bearer ?? (malClientId != null ? "X-MAL-CLIENT-ID " + malClientId : null)) ?? throw new TrackerOffline(Name + " didn't answer");
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.UserAgent = AniSkipService.UserAgent;
                req.Accept = "application/json";
                req.Timeout = req.ReadWriteTimeout = 8000;
                if (bearer != null) req.Headers["Authorization"] = "Bearer " + bearer;
                else if (malClientId != null) req.Headers["X-MAL-CLIENT-ID"] = malClientId;
                if (body != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    req.ContentType = contentType;
                    req.ContentLength = bytes.Length;
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return r.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr)
            {
                using (hr)
                {
                    // the site answered: 404 means "not on the list", anything else is a real refusal (bad token, bad request)
                    if (hr.StatusCode == HttpStatusCode.NotFound) return null;
                    string said = "";
                    try { using (var r = new StreamReader(hr.GetResponseStream(), Encoding.UTF8)) said = r.ReadToEnd(); } catch { }
                    // the sign-in stopped working (AniList tokens last a year and can't be renewed): connect again
                    if (auth && (hr.StatusCode == HttpStatusCode.Unauthorized || said.IndexOf("Invalid token", StringComparison.OrdinalIgnoreCase) >= 0))
                        throw new TrackerAuthExpired(Name + " sign-in expired (" + (int)hr.StatusCode + ")");
                    if ((int)hr.StatusCode == 429)
                        throw new TrackerRateLimited(Name + " is rate-limiting requests (429)");
                    throw new InvalidOperationException(Name + " refused the update (" + (int)hr.StatusCode + ")");
                }
            }
            catch (WebException ex) { throw new TrackerOffline(ex.Message); }
        }

        protected static string Form(params string[] kv)
        {
            var sb = new StringBuilder();
            for (int i = 0; i + 1 < kv.Length; i += 2) sb.Append(sb.Length > 0 ? "&" : "").Append(Uri.EscapeDataString(kv[i])).Append('=').Append(Uri.EscapeDataString(kv[i + 1]));
            return sb.ToString();
        }
    }

    // AniList: GraphQL with the token AniList shows after sign-in (implicit grant, pin redirect)
    sealed class AniListTracker : Tracker
    {
        public override string Site => "anilist";
        public override string Name => "AniList";
        public override int MediaId(JikanCandidate a) => a?.AniListId ?? 0;

        // saves the token only once AniList accepts it (a wrong paste would fail every sync later), off the UI thread
        public Task SignInAsync(string token) => Task.Run(() =>
        {
            token = (token ?? "").Trim();
            Dictionary<string, object> viewer = null;
            if (token.Length > 0)
            {
                string json;
                try { json = Send("POST", AniSkipService.AniListUrl, "{\"query\":\"query { Viewer { id name } }\"}", "application/json", true, token); }
                catch (TrackerOffline) { throw; }
                catch (InvalidOperationException) { json = null; }
                viewer = json == null ? null : MiniJson.Obj(MiniJson.Obj(MiniJson.Parse(json) as Dictionary<string, object>, "data"), "Viewer");
            }
            if (viewer == null) throw new InvalidOperationException("AniList didn't accept that token. Copy the whole token from the AniList page and try again.");
            Vault.Set(Site, new TrackerToken { Access = token });
        });

        public const string RedirectUrl = "https://anilist.co/api/v2/oauth/pin";   // the app's Redirect URL: AniList shows the token on this page

        public static string SignInUrl(string clientId) => "https://anilist.co/api/v2/oauth/authorize?client_id=" + Uri.EscapeDataString(clientId ?? "") + "&response_type=token";

        static string Status(string blend)
        {
            switch (blend)
            {
                case "completed": return "COMPLETED";
                case "planning": return "PLANNING";
                case "paused": return "PAUSED";
                case "dropped": return "DROPPED";
                case "rewatching": return "REPEATING";
                default: return "CURRENT";
            }
        }

        static string Blend_(string al)
        {
            switch (al)
            {
                case "COMPLETED": return "completed";
                case "PLANNING": return "planning";
                case "PAUSED": return "paused";
                case "DROPPED": return "dropped";
                case "REPEATING": return "rewatching";
                default: return "watching";
            }
        }

        string Gql(string query, string vars) =>
            Send("POST", AniSkipService.AniListUrl, "{\"query\":\"" + query.Replace("\"", "\\\"") + "\",\"variables\":" + (vars ?? "{}") + "}", "application/json");

        internal string SendGql(string query, string vars = null) => Gql(query, vars);

        static ListEntry Read(Dictionary<string, object> o) => o == null ? null : new ListEntry
        {
            Progress = (int)MiniJson.Num(o, "progress"),
            Status = Blend_(MiniJson.Str(o, "status")),
            EntryId = (int)MiniJson.Num(o, "id"),
        };

        public override Task<ListEntry> GetAsync(int mediaId, CancellationToken ct) => Task.Run(() =>
        {
            var json = Gql("query ($id: Int) { Media(id: $id) { mediaListEntry { id progress status } } }", "{\"id\":" + mediaId + "}");
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            return Read(MiniJson.Obj(MiniJson.Obj(MiniJson.Obj(root, "data"), "Media"), "mediaListEntry"));
        }, ct);

        public override Task<ListEntry> SetAsync(int mediaId, int progress, string status, CancellationToken ct) => Task.Run(() =>
        {
            var json = Gql("mutation ($id: Int, $p: Int, $s: MediaListStatus) { SaveMediaListEntry(mediaId: $id, progress: $p, status: $s) { id progress status } }",
                "{\"id\":" + mediaId + ",\"p\":" + progress + ",\"s\":\"" + Status(status) + "\"}");
            var entry = Read(MiniJson.Obj(MiniJson.Obj(MiniJson.Parse(json) as Dictionary<string, object>, "data"), "SaveMediaListEntry"));
            return entry ?? throw new InvalidOperationException("AniList didn't save the update");
        }, ct);

        public override Task RemoveAsync(int mediaId, ListEntry added, CancellationToken ct) => Task.Run(() =>
        {
            if (added?.EntryId > 0) Gql("mutation ($id: Int) { DeleteMediaListEntry(id: $id) { deleted } }", "{\"id\":" + added.EntryId + "}");
        }, ct);
    }

    // MyAnimeList: API v2 with OAuth (PKCE, plain). The user pastes the address the sign-in page sent them to.
    sealed class MalTracker : Tracker
    {
        public override string Site => "mal";
        public override string Name => "MAL";
        public string ClientId;
        public override int MediaId(JikanCandidate a) => a?.MalId ?? 0;
        const string Api = "https://api.myanimelist.net/v2/anime/";
        public const string RedirectUrl = "http://localhost";   // the app's Redirect URL; Blend doesn't listen there, the user pastes the address
        public const string AppType = "other";                  // no Client Secret: the token request sends only the Client ID
        public const string Description = "A personal video player that updates my anime list when I finish an episode";

        public static string SignInUrl(string clientId, string verifier) =>
            "https://myanimelist.net/v1/oauth2/authorize?response_type=code&client_id=" + Uri.EscapeDataString(clientId ?? "") +
            "&code_challenge=" + verifier + "&code_challenge_method=plain&state=blend";

        public static string NewVerifier()
        {
            var bytes = new byte[48];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        // "http://localhost/?code=abc&state=blend" or just "abc"
        public static string CodeFrom(string pasted)
        {
            string t = (pasted ?? "").Trim();
            int i = t.IndexOf("code=", StringComparison.Ordinal);
            if (i < 0) return t.Length > 0 && t.IndexOfAny(new[] { ' ', '/', '?' }) < 0 ? t : null;
            string rest = t.Substring(i + 5);
            int amp = rest.IndexOf('&');
            return Uri.UnescapeDataString(amp >= 0 ? rest.Substring(0, amp) : rest);
        }

        public Task SignInAsync(string code, string verifier) => Task.Run(() => Vault.Set(Site, Exchange(code, verifier)));

        public TrackerToken Exchange(string code, string verifier) =>
            Token(Send("POST", "https://myanimelist.net/v1/oauth2/token", Form("client_id", ClientId, "grant_type", "authorization_code", "code", code, "code_verifier", verifier), "application/x-www-form-urlencoded", false));

        static TrackerToken Token(string json)
        {
            var o = MiniJson.Parse(json) as Dictionary<string, object>;
            string access = MiniJson.Str(o, "access_token");
            if (string.IsNullOrEmpty(access)) throw new InvalidOperationException("MAL didn't give a sign-in token");
            return new TrackerToken { Access = access, Refresh = MiniJson.Str(o, "refresh_token"), ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)MiniJson.Num(o, "expires_in") };
        }

        internal void EnsureFreshToken() => Fresh();

        // MAL tokens last about a month: refresh a day before they run out
        void Fresh()
        {
            var t = Vault?.Get(Site);
            if (t == null || string.IsNullOrEmpty(t.Refresh) || t.ExpiresUtc == 0 || t.ExpiresUtc - DateTimeOffset.UtcNow.ToUnixTimeSeconds() > 86400) return;
            try
            {
                Vault.Set(Site, Token(Send("POST", "https://myanimelist.net/v1/oauth2/token", Form("client_id", ClientId ?? "", "grant_type", "refresh_token", "refresh_token", t.Refresh), "application/x-www-form-urlencoded", false)));
            }
            catch (TrackerOffline) { throw; }
            catch (InvalidOperationException)
            {
                throw new TrackerAuthExpired("MAL sign-in expired or was revoked. Reconnect MAL in Settings > Tracking.");
            }
        }

        static string Status(string blend) => blend == "planning" ? "plan_to_watch" : blend == "paused" ? "on_hold" : blend == "rewatching" ? "watching" : blend ?? "watching";
        static string Blend_(string mal) => mal == "plan_to_watch" ? "planning" : mal == "on_hold" ? "paused" : mal ?? "watching";

        static ListEntry Read(Dictionary<string, object> o)
        {
            if (o == null || MiniJson.Str(o, "status") == null) return null;
            bool rewatching = o.TryGetValue("is_rewatching", out var rw) &&
                (rw is bool b ? b : string.Equals(rw as string, "true", StringComparison.OrdinalIgnoreCase));
            return new ListEntry
            {
                Progress = (int)MiniJson.Num(o, "num_episodes_watched"),
                Status = Blend_(MiniJson.Str(o, "status")),
                IsRewatching = rewatching,
            };
        }

        public override Task<ListEntry> GetAsync(int mediaId, CancellationToken ct) => Task.Run(() =>
        {
            Fresh();
            var o = MiniJson.Parse(Send("GET", Api + mediaId + "?fields=my_list_status", null, null)) as Dictionary<string, object>;
            return Read(MiniJson.Obj(o, "my_list_status"));
        }, ct);

        public override Task<ListEntry> SetAsync(int mediaId, int progress, string status, CancellationToken ct) => Task.Run(() =>
        {
            Fresh();
            string body = status == "rewatching"
                ? Form("status", "completed", "is_rewatching", "true")
                : Form("status", Status(status), "num_watched_episodes", progress.ToString(CultureInfo.InvariantCulture));
            var json = Send("PATCH", Api + mediaId + "/my_list_status", body, "application/x-www-form-urlencoded");
            return Read(MiniJson.Parse(json) as Dictionary<string, object>) ?? throw new InvalidOperationException("MAL didn't save the update");
        }, ct);

        public override Task RemoveAsync(int mediaId, ListEntry added, CancellationToken ct) => Task.Run(() => { Fresh(); Send("DELETE", Api + mediaId + "/my_list_status", null, null); }, ct);

        // Season Folders: the Watching list, only shows still airing. Signed in: your own list (@me, Bearer).
        // Not signed in: a public list by user name, with the Client ID. Follows every page.
        public Task<List<JikanCandidate>> WatchingAiringAsync(string user, CancellationToken ct) => Task.Run(() =>
        {
            bool signedIn = Connected;
            if (!signedIn && string.IsNullOrWhiteSpace(user)) throw new InvalidOperationException("Enter your MAL user name");
            if (!signedIn && string.IsNullOrWhiteSpace(ClientId)) throw new InvalidOperationException("Enter your MAL Client ID");
            if (signedIn) Fresh();
            string url = "https://api.myanimelist.net/v2/users/" + (signedIn ? "@me" : Uri.EscapeDataString(user.Trim())) +
                "/animelist?status=watching&limit=1000&fields=status,alternative_titles,num_episodes,media_type,start_season,main_picture";
            var shows = new List<JikanCandidate>();
            var seen = new HashSet<int>();
            for (int page = 0; !string.IsNullOrEmpty(url) && page < 20; page++)
            {
                string json;
                try { json = signedIn ? Send("GET", url, null, null) : Send("GET", url, null, null, false, null, ClientId.Trim()); }
                catch (InvalidOperationException ex) when (!(ex is TrackerAuthExpired) && !(ex is TrackerRateLimited))
                {
                    throw new InvalidOperationException("MAL refused the request. Check the Client ID, and that the list is public.");
                }
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                var data = MiniJson.Arr(root, "data");
                if (data != null)
                    foreach (var item in data)
                    {
                        var node = MiniJson.Obj(item as Dictionary<string, object>, "node");
                        if (node == null || MiniJson.Str(node, "status") != "currently_airing") continue;
                        int id = (int)MiniJson.Num(node, "id");
                        if (id <= 0 || !seen.Add(id)) continue;
                        var alt = MiniJson.Obj(node, "alternative_titles");
                        int eps = (int)MiniJson.Num(node, "num_episodes"), year = (int)MiniJson.Num(MiniJson.Obj(node, "start_season"), "year");
                        string en = MiniJson.Str(alt, "en"), ja = MiniJson.Str(alt, "ja");
                        shows.Add(new JikanCandidate
                        {
                            MalId = id,
                            Title = MiniJson.Str(node, "title"),
                            TitleEnglish = string.IsNullOrWhiteSpace(en) ? null : en,
                            TitleJapanese = string.IsNullOrWhiteSpace(ja) ? null : ja,
                            Episodes = eps > 0 ? (int?)eps : null,
                            Year = year > 0 ? (int?)year : null,
                            Type = (MiniJson.Str(node, "media_type") ?? "").ToUpperInvariant(),
                            CoverUrl = MiniJson.Str(MiniJson.Obj(node, "main_picture"), "large"),
                        });
                    }
                url = MiniJson.Str(MiniJson.Obj(root, "paging"), "next");
            }
            return shows;
        }, ct);
    }

    // one site's change, kept so the toast's Undo can put it back
    sealed class SyncChange
    {
        public Tracker Tracker;
        public int MediaId;
        public ListEntry Before;     // null: Blend added the anime to the list
        public ListEntry After;
    }

    sealed class SyncOutcome
    {
        public List<SyncChange> Changes = new List<SyncChange>();
        public List<string> Queued = new List<string>(), Already = new List<string>(), Failed = new List<string>();
    }

    // When to update and how: forward only, Completed on the last episode, queued while offline.
    sealed class TrackerSync
    {
        public readonly List<Tracker> Trackers;
        readonly Settings st;
        readonly string queuePath;
        readonly object gate = new object();
        readonly HashSet<int> malPromptedIds = new HashSet<int>();
        public AnimeFolderStore Folders;

        public TrackerSync(Settings settings, TokenVault vault, string queueFile)
        {
            st = settings;
            queuePath = queueFile;
            Trackers = new List<Tracker> { new AniListTracker { Vault = vault }, new MalTracker { Vault = vault } };
        }

        public bool IsOn(Tracker t) => t.Connected && (t.Site == "anilist" ? st.TrackAniList : st.TrackMal);
        public bool IsMalOn { get { var m = Get("mal"); return m != null && IsOn(m); } }
        public IEnumerable<Tracker> Active => Trackers.Where(IsOn);
        public bool AnyOn => Active.Any();
        public Tracker Get(string site) => Trackers.FirstOrDefault(t => t.Site == site);

        public bool HasPromptedMal(int malId) { lock (gate) return malPromptedIds.Contains(malId); }
        public bool TryMarkMalPrompted(int malId) { if (malId <= 0) return false; lock (gate) return malPromptedIds.Add(malId); }

        public static MalStartPromptKind DecideMalStartPrompt(ListEntry now)
        {
            if (now == null) return MalStartPromptKind.AddWatching;
            if (now.IsRewatching || now.Status == "rewatching") return MalStartPromptKind.None;
            if (now.Status == "completed") return MalStartPromptKind.SetRewatching;
            if (now.Status == "planning") return MalStartPromptKind.SetWatching;
            return MalStartPromptKind.None;
        }

        // Checks MAL's current list status on anime start. Silent on offline/network errors.
        public async Task<MalStartPrompt> CheckMalStartPromptAsync(JikanCandidate anime, CancellationToken ct)
        {
            if (anime == null || anime.MalId <= 0) return null;
            var mal = Get("mal");
            if (mal == null || !IsOn(mal)) return null;
            if (HasPromptedMal(anime.MalId)) return null;
            try
            {
                var now = await mal.GetAsync(anime.MalId, ct).ConfigureAwait(false);
                var kind = DecideMalStartPrompt(now);
                if (kind == MalStartPromptKind.None) return null;
                return new MalStartPrompt { MalId = anime.MalId, AnimeName = anime.Name, Kind = kind, Current = now };
            }
            catch (TrackerOffline) { return null; }
            catch (TrackerAuthExpired) { return null; }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; }
        }

        // Sends the MAL status update only after the user explicitly confirms. Returns null on success or a plain error.
        public async Task<string> ApplyMalStartPromptAsync(MalStartPrompt prompt, CancellationToken ct)
        {
            if (prompt == null || prompt.MalId <= 0 || prompt.Kind == MalStartPromptKind.None) return null;
            var mal = Get("mal");
            if (mal == null || !IsOn(mal)) return "MAL isn't connected";
            try
            {
                await mal.SetAsync(prompt.MalId, prompt.TargetProgress, prompt.TargetStatus, ct).ConfigureAwait(false);
                return null;
            }
            catch (TrackerOffline) { return "Couldn't update MAL: you're offline"; }
            catch (TrackerAuthExpired) { return "MAL sign-in expired: reconnect in Settings > Tracking"; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Crash(ex); return "Couldn't update MAL"; }
        }

        // ---------------------------------------------------------------- the rules (pure, tested)
        public static bool Due(Settings st, double pos, double dur, double playedSec, double? outroStart, bool eof)
        {
            if (st.TrackWhen == "manual" || dur <= 0) return false;
            // skipping through an episode doesn't count: enough of it must really play (never more than half a short one)
            if (playedSec < Math.Min(st.TrackMinMinutes * 60.0, dur * 0.5)) return false;
            switch (st.TrackWhen)
            {
                case "end": return eof || pos >= dur - 2;
                case "outro": return outroStart.HasValue ? pos >= outroStart.Value - 0.5 : eof || pos / dur >= 0.9;
                default: return eof || pos / dur * 100 >= st.TrackPercent;
            }
        }

        public static string StatusFor(int ep, int? episodes) => episodes.HasValue && episodes.Value > 0 && ep >= episodes.Value ? "completed" : "watching";

        // forward only: never lower progress, never touch a finished show unless this moves it on
        public static bool ShouldUpdate(ListEntry now, int ep) => now == null || ep > now.Progress;

        // ---------------------------------------------------------------- syncing
        public async Task<SyncOutcome> SyncAsync(JikanCandidate anime, int ep, string folder, CancellationToken ct)
        {
            var outcome = new SyncOutcome();
            // "ep 25" of a 23-episode season is a later season's numbering: never mark this one Completed from it
            if (anime.Episodes.HasValue && ep > anime.Episodes.Value) { outcome.Failed.Add("ep " + ep + " is past the last episode (" + anime.Episodes.Value + ")"); return outcome; }
            await FlushQueueAsync(ct).ConfigureAwait(false);
            foreach (var t in Active.ToList())
            {
                int id = t.MediaId(anime);
                if (id <= 0) { outcome.Failed.Add(t.Name + " (no id for this anime)"); continue; }
                try
                {
                    var before = await t.GetAsync(id, ct).ConfigureAwait(false);
                    if (!ShouldUpdate(before, ep)) { outcome.Already.Add(t.Name); continue; }
                    var after = await t.SetAsync(id, ep, StatusFor(ep, anime.Episodes), ct).ConfigureAwait(false);
                    outcome.Changes.Add(new SyncChange { Tracker = t, MediaId = id, Before = before, After = after });
                    Folders?.MarkSynced(folder, t.Site, id, before?.Progress ?? -1, ep);
                }
                catch (TrackerOffline) { Enqueue(t.Site, id, ep, anime.Episodes); outcome.Queued.Add(t.Name); }
                catch (OperationCanceledException) { throw; }
                catch (TrackerAuthExpired ex) { Log.Note("tracker sync: " + ex.Message); outcome.Failed.Add(t.Name + " (sign-in expired: reconnect in Settings > Tracking)"); }
                catch (Exception ex) { Log.Crash(ex); outcome.Failed.Add(t.Name); }
            }
            return outcome;
        }

        // "mark as watching" when an episode starts: only lists that don't have it as watching or finished
        public async Task<List<string>> MarkWatchingAsync(JikanCandidate anime, CancellationToken ct)
        {
            var results = new List<string>();   // one line per site, for the log
            foreach (var t in Active.ToList())
            {
                int id = t.MediaId(anime);
                if (id <= 0) { results.Add(t.Name + ": no id for this anime"); continue; }
                try
                {
                    var now = await t.GetAsync(id, ct).ConfigureAwait(false);
                    if (now != null && (now.Status == "watching" || now.Status == "completed" || now.Status == "rewatching")) { results.Add(t.Name + ": already " + now.Status + ", left as is"); continue; }
                    await t.SetAsync(id, now?.Progress ?? 0, "watching", ct).ConfigureAwait(false);
                    results.Add(t.Name + ": set to Watching");
                }
                catch (TrackerOffline) { results.Add(t.Name + ": offline, not set"); }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { results.Add(t.Name + ": failed, " + ex.Message); }
            }
            return results;
        }

        // the toast's Undo: each site goes back to what it had (an anime Blend added comes off the list)
        public async Task<int> UndoAsync(SyncOutcome o, CancellationToken ct)
        {
            int n = 0;
            foreach (var c in o.Changes)
            {
                try
                {
                    if (c.Before == null) await c.Tracker.RemoveAsync(c.MediaId, c.After, ct).ConfigureAwait(false);
                    else await c.Tracker.SetAsync(c.MediaId, c.Before.Progress, c.Before.Status, ct).ConfigureAwait(false);
                    n++;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Crash(ex); }
            }
            return n;
        }

        // the match was changed after syncing: put the old anime back as it was, carry the progress to the new one
        public async Task<int> MoveProgressAsync(List<SyncMark> marks, JikanCandidate to, CancellationToken ct)
        {
            int n = 0;
            foreach (var m in marks)
            {
                var t = Get(m.Site);
                if (t == null || !t.Connected) continue;
                try
                {
                    var now = await t.GetAsync(m.MediaId, ct).ConfigureAwait(false);
                    // not on the list before Blend: take it off again; otherwise put the old progress back
                    if (now != null && m.Before < 0) await t.RemoveAsync(m.MediaId, now, ct).ConfigureAwait(false);
                    else if (now != null) await t.SetAsync(m.MediaId, m.Before, m.Before == 0 ? "planning" : now.Status == "completed" ? "watching" : now.Status, ct).ConfigureAwait(false);
                    int id = t.MediaId(to);
                    if (id > 0)
                    {
                        var dest = await t.GetAsync(id, ct).ConfigureAwait(false);
                        if (ShouldUpdate(dest, m.MaxEp)) await t.SetAsync(id, m.MaxEp, StatusFor(m.MaxEp, to.Episodes), ct).ConfigureAwait(false);
                    }
                    n++;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Crash(ex); }
            }
            return n;
        }

        // ---------------------------------------------------------------- offline queue (%APPDATA%\Blend\trackqueue.ini)
        internal void Enqueue(string site, int id, int ep, int? total)
        {
            lock (gate)
            {
                var lines = ReadQueue().Where(l => !(l[0] == site && l[1] == id.ToString(CultureInfo.InvariantCulture))).Select(l => string.Join("\t", l)).ToList();
                lines.Add(string.Join("\t", site, id.ToString(CultureInfo.InvariantCulture), ep.ToString(CultureInfo.InvariantCulture), (total ?? 0).ToString(CultureInfo.InvariantCulture)));
                WriteQueue(lines);
            }
        }

        List<string[]> ReadQueue()
        {
            try { return File.Exists(queuePath) ? File.ReadAllLines(queuePath).Select(l => l.Split('\t')).Where(p => p.Length == 4).ToList() : new List<string[]>(); }
            catch { return new List<string[]>(); }
        }

        void WriteQueue(List<string> lines)
        {
            try
            {
                if (lines.Count == 0) { if (File.Exists(queuePath)) File.Delete(queuePath); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(queuePath));
                File.WriteAllLines(queuePath, lines);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public int QueuedCount { get { lock (gate) return ReadQueue().Count; } }

        public async Task<int> FlushQueueAsync(CancellationToken ct)
        {
            List<string[]> items;
            lock (gate) items = ReadQueue();
            if (items.Count == 0) return 0;
            var done = new HashSet<string>();   // lines handled now; anything queued meanwhile stays
            int sent = 0;
            foreach (var p in items)
            {
                var t = Get(p[0]);
                if (t == null || !t.Connected || !int.TryParse(p[1], out int id) || !int.TryParse(p[2], out int ep)) { done.Add(string.Join("\t", p)); continue; }
                int.TryParse(p[3], out int total);
                try
                {
                    var now = await t.GetAsync(id, ct).ConfigureAwait(false);
                    if (ShouldUpdate(now, ep)) await t.SetAsync(id, ep, StatusFor(ep, total), ct).ConfigureAwait(false);
                    sent++;
                }
                catch (TrackerOffline) { continue; }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Crash(ex); }
                done.Add(string.Join("\t", p));
            }
            lock (gate) WriteQueue(ReadQueue().Select(l => string.Join("\t", l)).Where(l => !done.Contains(l)).ToList());
            return sent;
        }
    }
}
