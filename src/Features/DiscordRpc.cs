using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace Blend
{
    // what Blend wants Discord to show: the Crunchyroll-style card (round 2 item 2)
    sealed class DiscordCard
    {
        public bool Active;
        public string Title, EpisodeTitle, Cover, AnimePage;
        public int? Season, Episode;
        public bool Paused;
        public double Position, Duration, Speed = 1;
        public long CapturedUtcSec;
    }

    // Talks to the local Discord desktop app over its named pipe (\\.\pipe\discord-ipc-0..9) with zero packages.
    // Runs entirely on one background thread, updates at most once every 15s when state changes, retries quietly
    // every 30s if Discord isn't running, never sends the file path, and never blocks or crashes the UI.
    sealed class DiscordRpc : IDisposable
    {
        // Blend's public Discord Application ID; discordclientid= in settings.ini overrides it.
        public const string ClientId = "1578528094682095666";
        public const string LargeImageKey = "blend_logo";      // Rich Presence art asset on that application

        public static string EffectiveClientId(string customId) => !string.IsNullOrWhiteSpace(customId) ? customId.Trim() : ClientId;
        public static bool IsConfiguredWith(string customId) => !string.IsNullOrWhiteSpace(EffectiveClientId(customId));
        public static bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);

        public const int OpHandshake = 0, OpFrame = 1, OpClose = 2, OpPing = 3, OpPong = 4;
        public const int ActivityTypeWatching = 3;
        public const int MinUpdateIntervalMs = 15000;
        public const int ReconnectDelayMs = 30000;

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread worker;
        volatile bool disposed;
        volatile bool enabled;
        volatile string clientId = ClientId;
        DiscordCard desired = new DiscordCard();
        public DiscordCard WantedForTest { get { lock (gate) return desired; } }

        // Last sent state for change & rate-limit tracking
        string lastSentSig;
        bool lastSentActive;
        long lastSendTickMs = -MinUpdateIntervalMs;

        // connect: false keeps it off the pipe (tests read WantedForTest instead)
        public DiscordRpc(bool connect = true)
        {
            if (!connect) return;
            worker = new Thread(Loop) { IsBackground = true, Name = "BlendDiscordRpc" };
            worker.Start();
        }

        public void SetClientId(string customId)
        {
            string next = EffectiveClientId(customId);
            if (string.Equals(clientId, next, StringComparison.Ordinal)) return;
            clientId = next;
            if (string.IsNullOrWhiteSpace(next)) enabled = false;
            wake.Set();
        }

        public void SetEnabled(bool on)
        {
            bool effective = on && !string.IsNullOrWhiteSpace(clientId);
            if (enabled == effective) return;
            enabled = effective;
            if (!effective) Clear();
            else wake.Set();
        }

        // anime: the shared match (feature 1), when there is a confident one; posterOn: send its AniList cover as the picture
        public void Update(string filePath, string mediaTitle, bool hasFile, bool paused, double positionSec, JikanCandidate anime = null, bool posterOn = false,
            double duration = 0, double speed = 1, string episodeTitle = null, string linkSite = null)
        {
            if (disposed || !enabled || string.IsNullOrWhiteSpace(clientId)) return;
            if (!hasFile || string.IsNullOrEmpty(filePath)) { Clear(); return; }

            var parsed = AniSkipService.ParseFileName(filePath);
            string title = !string.IsNullOrWhiteSpace(parsed.Title)
                ? parsed.Title
                : !string.IsNullOrWhiteSpace(mediaTitle) ? CleanTitle(mediaTitle) : Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(title)) title = "Watching a video";
            if (anime != null && !string.IsNullOrWhiteSpace(anime.Name)) title = anime.Name;
            string cover = posterOn ? PosterUrl(anime?.CoverUrl) : null;

            int? season = parsed.Season;
            if (!season.HasValue && anime != null) AniSkipService.SplitSeason(anime.Name, out season, out _);
            lock (gate)
            {
                desired = new DiscordCard
                {
                    Active = true,
                    Title = title,
                    EpisodeTitle = string.IsNullOrWhiteSpace(episodeTitle) ? null : episodeTitle.Trim(),
                    Season = season,
                    Episode = parsed.Episode,
                    Cover = cover,
                    Paused = paused,
                    Position = Math.Max(0, positionSec),
                    Duration = Math.Max(0, duration),
                    Speed = speed > 0 ? speed : 1,
                    AnimePage = AnimePage(anime, linkSite),
                    CapturedUtcSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                };
            }
            wake.Set();
        }

        public void Clear()
        {
            lock (gate) desired = new DiscordCard { Active = false };
            wake.Set();
        }

        static string CleanTitle(string s)
        {
            // Never leak a path or drive letter even if media-title fell back to one
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0 || FolderList.IsVideo(s ?? "")) s = Path.GetFileNameWithoutExtension(s);
            return (s ?? "").Trim();
        }

        // ---------------------------------------------------------------- pure framing & JSON builders (tested)
        public static byte[] EncodeFrame(int opcode, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json ?? "");
            byte[] buf = new byte[8 + payload.Length];
            BitConverter.GetBytes(opcode).CopyTo(buf, 0);
            BitConverter.GetBytes(payload.Length).CopyTo(buf, 4);
            Buffer.BlockCopy(payload, 0, buf, 8, payload.Length);
            return buf;
        }

        public static bool TryDecodeFrame(byte[] data, out int opcode, out string json)
        {
            opcode = 0; json = null;
            if (data == null || data.Length < 8) return false;
            opcode = BitConverter.ToInt32(data, 0);
            int len = BitConverter.ToInt32(data, 4);
            if (len < 0 || data.Length < 8 + len) return false;
            json = Encoding.UTF8.GetString(data, 8, len);
            return true;
        }

        static string JsonEsc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string BuildHandshakeJson(string clientId) =>
            "{\"v\":1,\"client_id\":\"" + JsonEsc(clientId) + "\"}";

        // only a plain https image link goes to Discord; anything else falls back to the Blend logo
        // AniList's "large" cover (230 wide, saved with folders matched before) has the same poster at 460 wide under /cover/large/
        public static string PosterUrl(string url) =>
            !string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && url.Length <= 256 && url.IndexOf('"') < 0
                ? (url.StartsWith("https://s4.anilist.co/file/anilistcdn/media/anime/cover/medium/", StringComparison.Ordinal) ? url.Replace("/cover/medium/", "/cover/large/") : url)
                : null;

        // button 1, always there: the Minibar launcher's download page
        public const string MinibarLabel = "Get Minibar", MinibarUrl = "https://iiipingo.dev/";

        // what Discord did with an update, from its reply: "accepted, buttons: ..." or "refused: code message"
        public static string ReplySummary(string json)
        {
            try
            {
                var o = MiniJson.Parse(json) as System.Collections.Generic.Dictionary<string, object>;
                var data = MiniJson.Obj(o, "data");
                if (MiniJson.Str(o, "evt") == "ERROR" || data != null && data.ContainsKey("code") && !data.ContainsKey("type"))
                    return "refused: " + MiniJson.Num(data, "code").ToString(CultureInfo.InvariantCulture) + " " + MiniJson.Str(data, "message");
                var b = data != null && data.TryGetValue("buttons", out var v) ? v as System.Collections.Generic.List<object> : null;
                return b != null && b.Count > 0 ? "accepted, buttons: " + string.Join(", ", b.Select(x => x as string)) : "accepted, no buttons";
            }
            catch { return "unreadable reply"; }
        }

        // the anime's page on the chosen site, else the other site; null for None or when the anime isn't known for sure
        public static string AnimePage(JikanCandidate anime, string site)
        {
            if (anime == null || site == "none") return null;
            string mal = anime.MalId > 0 ? "https://myanimelist.net/anime/" + anime.MalId.ToString(CultureInfo.InvariantCulture) : null;
            string al = anime.AniListId > 0 ? "https://anilist.co/anime/" + anime.AniListId.ToString(CultureInfo.InvariantCulture) : null;
            return site == "mal" ? mal ?? al : al ?? mal;
        }

        // "S1E1", or "Ep 5" when the season is unknown
        public static string SeasonEpisode(int? season, int? episode) =>
            !(episode > 0) ? null : season > 0 ? "S" + season.Value.ToString(CultureInfo.InvariantCulture) + "E" + episode.Value.ToString(CultureInfo.InvariantCulture) : "Ep " + episode.Value.ToString(CultureInfo.InvariantCulture);

        public static string Clock(double sec)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(sec)));
            return t.TotalHours >= 1 ? ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + t.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        }

        public static string BuildActivityJson(int pid, string title, int? episode, bool paused, double positionSec, long utcNowSec, string nonce, string coverUrl = null) =>
            BuildActivityJson(pid, new DiscordCard { Title = title, Episode = episode, Paused = paused, Position = positionSec, Cover = coverUrl }, utcNowSec, nonce);

        // line 1 the anime, line 2 the episode title (or the paused spot), line 3 (the picture's text) S1E1.
        // Playing sends start and end so Discord draws the bar; paused sends neither, since Discord can't pause a bar.
        public static string BuildActivityJson(int pid, DiscordCard c, long utcNowSec, string nonce)
        {
            string details = JsonEsc(string.IsNullOrWhiteSpace(c.Title) ? "Watching" : c.Title);
            string se = SeasonEpisode(c.Season, c.Episode);
            string state = c.Paused
                ? "Paused at " + Clock(c.Position) + (c.Duration > 0 ? " / " + Clock(c.Duration) : "")
                : c.EpisodeTitle ?? (c.Episode > 0 ? "Episode " + c.Episode.Value.ToString(CultureInfo.InvariantCulture) : null);
            var sb = new StringBuilder();
            sb.Append("{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":").Append(pid.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"activity\":{\"type\":").Append(ActivityTypeWatching);
            sb.Append(",\"details\":\"").Append(details).Append('"');
            if (state != null) sb.Append(",\"state\":\"").Append(JsonEsc(state)).Append('"');
            if (!c.Paused)
            {
                long start = Math.Max(0, utcNowSec - (long)Math.Floor(Math.Max(0, c.Position)));
                sb.Append(",\"timestamps\":{\"start\":").Append(start.ToString(CultureInfo.InvariantCulture));
                if (c.Duration > 0) sb.Append(",\"end\":").Append((start + (long)Math.Round(c.Duration)).ToString(CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            // at most 2 buttons, labels up to 32 characters, https links: Discord drops the whole list otherwise
            sb.Append(",\"buttons\":[{\"label\":\"").Append(MinibarLabel).Append("\",\"url\":\"").Append(MinibarUrl).Append("\"}");
            if (c.AnimePage != null && c.AnimePage.StartsWith("https://", StringComparison.Ordinal))
                sb.Append(",{\"label\":\"").Append(c.AnimePage.Contains("myanimelist") ? "View on MyAnimeList" : "View on AniList").Append("\",\"url\":\"").Append(JsonEsc(c.AnimePage)).Append("\"}");
            sb.Append(']');
            if (PosterUrl(c.Cover) is string poster)
                sb.Append(",\"assets\":{\"large_image\":\"").Append(JsonEsc(poster)).Append("\",\"large_text\":\"").Append(se != null ? JsonEsc(se) : details)
                  .Append("\",\"small_image\":\"").Append(LargeImageKey).Append("\",\"small_text\":\"Blend\"}");
            else sb.Append(",\"assets\":{\"large_image\":\"").Append(LargeImageKey).Append("\",\"large_text\":\"").Append(se != null ? JsonEsc(se) : "Blend").Append("\"}");
            sb.Append("}},\"nonce\":\"").Append(JsonEsc(nonce ?? "1")).Append("\"}");
            return sb.ToString();
        }

        public static string BuildClearJson(int pid, string nonce) =>
            "{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":" + pid.ToString(CultureInfo.InvariantCulture) +
            ",\"activity\":null},\"nonce\":\"" + JsonEsc(nonce ?? "1") + "\"}";

        public static string StateSignature(bool active, string title, int? episode, bool paused, double positionSec, long utcNowSec) =>
            Signature(new DiscordCard { Active = active, Title = title, Episode = episode, Paused = paused, Position = positionSec }, utcNowSec);

        // what the card shows; when it changes, Blend sends an update. The first part (mode, title, episode) changing is urgent.
        public static string Signature(DiscordCard c, long utcNowSec)
        {
            if (!c.Active) return "OFF";
            string head = (c.Paused ? "P" : "A") + "|" + c.Title + "|" + (c.Episode?.ToString(CultureInfo.InvariantCulture) ?? "");
            string tail = "|" + c.EpisodeTitle + "|" + c.Season + "|" + c.Cover + "|" + c.AnimePage + "|" + Math.Round(c.Duration);
            // paused: the spot as text, so a long pause never counts up
            if (c.Paused) return head + "|" + Math.Floor(c.Position).ToString(CultureInfo.InvariantCulture) + tail;
            // playing: the bar's start, bucketed to 5 s so playback jitter isn't a change; a seek or a speed change moves it
            long startBucket = (utcNowSec - (long)Math.Floor(Math.Max(0, c.Position))) / 5;
            return head + "|" + startBucket + "|x" + Math.Round(c.Speed, 2).ToString(CultureInfo.InvariantCulture) + tail;
        }

        public const int UrgentIntervalMs = 4000;   // Discord takes about 5 updates per 20 s

        public static bool ShouldSend(string prevSig, string nextSig, bool nextActive, long nowMs, long lastSentMs)
        {
            if (string.Equals(prevSig, nextSig, StringComparison.Ordinal)) return false;
            if (!nextActive) return true; // clearing status sends right away
            // pause, resume, a new episode or a speed change: soon; anything else at most every 15 s
            bool urgent = prevSig == null || Head(prevSig) != Head(nextSig) || Speed(prevSig) != Speed(nextSig);
            return nowMs - lastSentMs >= (urgent ? UrgentIntervalMs : MinUpdateIntervalMs);
        }

        static string Head(string sig) { var p = sig.Split('|'); return p.Length >= 3 ? p[0] + "|" + p[1] + "|" + p[2] : sig; }
        static string Speed(string sig) => sig.Split('|').FirstOrDefault(x => x.StartsWith("x")) ?? "";

        // ---------------------------------------------------------------- single background IPC loop
        void Loop()
        {
            NamedPipeClientStream pipe = null;
            string connectedClientId = null;
            var sw = Stopwatch.StartNew();
            int pid = Process.GetCurrentProcess().Id;
            long nextConnectTryMs = 0;
            bool connectFailLogged = false;

            try
            {
                while (!disposed)
                {
                    DiscordCard want;
                    lock (gate) want = desired;
                    string curId = clientId;

                    if (!enabled || string.IsNullOrWhiteSpace(curId))
                    {
                        if (pipe != null && pipe.IsConnected && lastSentActive)
                        {
                            TrySendFrame(pipe, OpFrame, BuildClearJson(pid, Guid.NewGuid().ToString("N")));
                            lastSentActive = false;
                            lastSentSig = "OFF";
                        }
                        ClosePipe(ref pipe);
                        connectedClientId = null;
                        wake.WaitOne(1000);
                        continue;
                    }

                    if (pipe != null && !string.Equals(connectedClientId, curId, StringComparison.Ordinal))
                    {
                        ClosePipe(ref pipe);
                        connectedClientId = null;
                        nextConnectTryMs = 0;
                    }

                    if (pipe == null || !pipe.IsConnected)
                    {
                        ClosePipe(ref pipe);
                        connectedClientId = null;
                        if (!want.Active) { wake.WaitOne(1000); continue; }
                        long now = sw.ElapsedMilliseconds;
                        if (now < nextConnectTryMs)
                        {
                            wake.WaitOne((int)Math.Min(1000, nextConnectTryMs - now));
                            continue;
                        }
                        pipe = TryConnect(curId);
                        if (pipe == null)
                        {
                            if (!connectFailLogged) { Log.Note("discord status: Discord isn't running or refused the connection; retrying every 30 s"); connectFailLogged = true; }
                            nextConnectTryMs = sw.ElapsedMilliseconds + ReconnectDelayMs;
                            wake.WaitOne(1000);
                            continue;
                        }
                        connectedClientId = curId;
                        connectFailLogged = false;
                        Log.Note("discord status: connected to Discord");
                        lastSentSig = null;
                        lastSentActive = false;
                    }

                    long tick = sw.ElapsedMilliseconds;
                    string sig = Signature(want, want.CapturedUtcSec);
                    if (ShouldSend(lastSentSig, sig, want.Active, tick, lastSendTickMs))
                    {
                        string payload = want.Active
                            ? BuildActivityJson(pid, want, want.CapturedUtcSec, Guid.NewGuid().ToString("N"))
                            : BuildClearJson(pid, Guid.NewGuid().ToString("N"));
                        if (TrySendFrame(pipe, OpFrame, payload))
                        {
                            lastSentSig = sig;
                            lastSentActive = want.Active;
                            lastSendTickMs = tick;
                            Log.Note("discord status: sent " + (want.Active ? (want.Paused ? "paused" : "playing with the bar") + ", " + want.Title + " / " + (want.EpisodeTitle ?? "-") + " / " +
                                (SeasonEpisode(want.Season, want.Episode) ?? "-") + ", buttons: " + MinibarLabel + (want.AnimePage != null ? " + " + want.AnimePage : "") + "; payload = " + payload : "clear"));
                            string reply = DrainIncoming(pipe);
                            if (want.Active) Log.Note("discord reply: " + (reply != null ? ReplySummary(reply) : "none read"));
                        }
                        else
                        {
                            ClosePipe(ref pipe);
                            nextConnectTryMs = sw.ElapsedMilliseconds + ReconnectDelayMs;
                        }
                    }

                    wake.WaitOne(1000);
                }

                // Clean clear on exit
                if (pipe != null && pipe.IsConnected && lastSentActive)
                    TrySendFrame(pipe, OpFrame, BuildClearJson(pid, Guid.NewGuid().ToString("N")));
            }
            catch { }
            finally { ClosePipe(ref pipe); }
        }

        static NamedPipeClientStream TryConnect(string appId)
        {
            for (int i = 0; i < 10; i++)
            {
                NamedPipeClientStream p = null;
                try
                {
                    p = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut);
                    p.Connect(300);
                    if (!TrySendFrame(p, OpHandshake, BuildHandshakeJson(appId))) { p.Dispose(); continue; }
                    if (!TryReadFrame(p, out int op, out _) || op == OpClose) { p.Dispose(); continue; }
                    return p;
                }
                catch { try { p?.Dispose(); } catch { } }
            }
            return null;
        }

        static bool TrySendFrame(NamedPipeClientStream pipe, int op, string json)
        {
            try
            {
                byte[] frame = EncodeFrame(op, json);
                pipe.Write(frame, 0, frame.Length);
                pipe.Flush();
                return true;
            }
            catch { return false; }
        }

        static bool TryReadFrame(NamedPipeClientStream pipe, out int opcode, out string json)
        {
            opcode = 0; json = null;
            try
            {
                byte[] hdr = ReadExact(pipe, 8);
                if (hdr == null) return false;
                opcode = BitConverter.ToInt32(hdr, 0);
                int len = BitConverter.ToInt32(hdr, 4);
                if (len < 0 || len > 1024 * 1024) return false;
                byte[] body = len > 0 ? ReadExact(pipe, len) : new byte[0];
                if (body == null) return false;
                json = Encoding.UTF8.GetString(body);
                return true;
            }
            catch { return false; }
        }

        static byte[] ReadExact(Stream s, int count)
        {
            byte[] buf = new byte[count];
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) return null;
                got += n;
            }
            return buf;
        }

        // Discord's answer to the update (its own client hides the buttons, so this is how to tell they were kept)
        static string DrainIncoming(NamedPipeClientStream pipe)
        {
            try
            {
                // Respond to Discord's reply without blocking forever (ReadFrame only after we sent SET_ACTIVITY)
                if (!TryReadFrame(pipe, out int op, out string json)) return null;
                if (op == OpPing) { TrySendFrame(pipe, OpPong, json); return null; }
                return json;
            }
            catch { return null; }
        }

        static void ClosePipe(ref NamedPipeClientStream pipe)
        {
            if (pipe == null) return;
            try { pipe.Dispose(); } catch { }
            pipe = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            wake.Set();
            try { if (worker != null && worker.IsAlive) worker.Join(1500); } catch { }
            wake.Dispose();
        }
    }
}
