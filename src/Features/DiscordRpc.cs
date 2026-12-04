using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Blend
{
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

        sealed class WantState
        {
            public bool Active;
            public string Title;
            public int? Episode;
            public bool Paused;
            public double Position;
            public long CapturedUtcSec;
        }

        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread worker;
        volatile bool disposed;
        volatile bool enabled;
        volatile string clientId = ClientId;
        WantState desired = new WantState();

        // Last sent state for change & rate-limit tracking
        string lastSentSig;
        bool lastSentActive;
        long lastSendTickMs = -MinUpdateIntervalMs;

        public DiscordRpc()
        {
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

        public void Update(string filePath, string mediaTitle, bool hasFile, bool paused, double positionSec)
        {
            if (disposed || !enabled || string.IsNullOrWhiteSpace(clientId)) return;
            if (!hasFile || string.IsNullOrEmpty(filePath)) { Clear(); return; }

            var parsed = AniSkipService.ParseFileName(filePath);
            string title = !string.IsNullOrWhiteSpace(parsed.Title)
                ? parsed.Title
                : !string.IsNullOrWhiteSpace(mediaTitle) ? CleanTitle(mediaTitle) : Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(title)) title = "Watching a video";

            lock (gate)
            {
                desired = new WantState
                {
                    Active = true,
                    Title = title,
                    Episode = parsed.Episode,
                    Paused = paused,
                    Position = Math.Max(0, positionSec),
                    CapturedUtcSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                };
            }
            wake.Set();
        }

        public void Clear()
        {
            lock (gate) desired = new WantState { Active = false };
            wake.Set();
        }

        static string CleanTitle(string s)
        {
            // Never leak a path or drive letter even if media-title fell back to one
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0) s = Path.GetFileNameWithoutExtension(s);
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

        public static string BuildActivityJson(int pid, string title, int? episode, bool paused, double positionSec, long utcNowSec, string nonce)
        {
            string details = JsonEsc(title ?? "Watching");
            string state = paused ? "Paused" : (episode.HasValue && episode.Value > 0 ? "Episode " + episode.Value.ToString(CultureInfo.InvariantCulture) : null);
            var sb = new StringBuilder();
            sb.Append("{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":").Append(pid.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"activity\":{\"type\":").Append(ActivityTypeWatching);
            sb.Append(",\"details\":\"").Append(details).Append('"');
            if (state != null) sb.Append(",\"state\":\"").Append(JsonEsc(state)).Append('"');
            if (!paused)
            {
                long start = Math.Max(0, utcNowSec - (long)Math.Floor(Math.Max(0, positionSec)));
                sb.Append(",\"timestamps\":{\"start\":").Append(start.ToString(CultureInfo.InvariantCulture)).Append('}');
            }
            sb.Append(",\"assets\":{\"large_image\":\"").Append(LargeImageKey).Append("\",\"large_text\":\"Blend\"}");
            sb.Append("}},\"nonce\":\"").Append(JsonEsc(nonce ?? "1")).Append("\"}");
            return sb.ToString();
        }

        public static string BuildClearJson(int pid, string nonce) =>
            "{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":" + pid.ToString(CultureInfo.InvariantCulture) +
            ",\"activity\":null},\"nonce\":\"" + JsonEsc(nonce ?? "1") + "\"}";

        public static string StateSignature(bool active, string title, int? episode, bool paused, double positionSec, long utcNowSec)
        {
            if (!active) return "OFF";
            if (paused) return "P|" + title + "|" + (episode?.ToString(CultureInfo.InvariantCulture) ?? "");
            // Bucket start timestamp to 5s so tiny playback jitter doesn't count as a state change
            long startBucket = (utcNowSec - (long)Math.Floor(Math.Max(0, positionSec))) / 5;
            return "A|" + title + "|" + (episode?.ToString(CultureInfo.InvariantCulture) ?? "") + "|" + startBucket;
        }

        public static bool ShouldSend(string prevSig, string nextSig, bool nextActive, long nowMs, long lastSentMs)
        {
            if (string.Equals(prevSig, nextSig, StringComparison.Ordinal)) return false;
            if (!nextActive) return true; // clearing status sends right away
            return nowMs - lastSentMs >= MinUpdateIntervalMs;
        }

        // ---------------------------------------------------------------- single background IPC loop
        void Loop()
        {
            NamedPipeClientStream pipe = null;
            string connectedClientId = null;
            var sw = Stopwatch.StartNew();
            int pid = Process.GetCurrentProcess().Id;
            long nextConnectTryMs = 0;

            try
            {
                while (!disposed)
                {
                    WantState want;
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
                            nextConnectTryMs = sw.ElapsedMilliseconds + ReconnectDelayMs;
                            wake.WaitOne(1000);
                            continue;
                        }
                        connectedClientId = curId;
                        lastSentSig = null;
                        lastSentActive = false;
                    }

                    long tick = sw.ElapsedMilliseconds;
                    string sig = StateSignature(want.Active, want.Title, want.Episode, want.Paused, want.Position, want.CapturedUtcSec);
                    if (ShouldSend(lastSentSig, sig, want.Active, tick, lastSendTickMs))
                    {
                        string payload = want.Active
                            ? BuildActivityJson(pid, want.Title, want.Episode, want.Paused, want.Position, want.CapturedUtcSec, Guid.NewGuid().ToString("N"))
                            : BuildClearJson(pid, Guid.NewGuid().ToString("N"));
                        if (TrySendFrame(pipe, OpFrame, payload))
                        {
                            lastSentSig = sig;
                            lastSentActive = want.Active;
                            lastSendTickMs = tick;
                            DrainIncoming(pipe);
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

        static void DrainIncoming(NamedPipeClientStream pipe)
        {
            try
            {
                // Respond to Discord's reply without blocking forever (ReadFrame only after we sent SET_ACTIVITY)
                if (TryReadFrame(pipe, out int op, out string json) && op == OpPing)
                    TrySendFrame(pipe, OpPong, json);
            }
            catch { }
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
            try { if (worker.IsAlive) worker.Join(1500); } catch { }
            wake.Dispose();
        }
    }
}
