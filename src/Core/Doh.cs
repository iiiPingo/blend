using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Built-in encrypted DNS (DNS over HTTPS), so nobody has to change Windows DNS settings.
    // .NET Framework 4.8 has no connect hook for HttpClient, so names are resolved here and Blend's web requests (and mpv, when
    // asked) go through a small proxy on 127.0.0.1 that connects to the address DoH gave. TLS stays end to end with the real site.
    static class DohProviders
    {
        // DoH endpoints (RFC 8484), and the provider's own address as a way in when its name can't be looked up
        public static string Template(string provider)
        {
            switch (provider)
            {
                case "cloudflare": return "https://cloudflare-dns.com/dns-query";
                case "google": return "https://dns.google/dns-query";
                case "quad9": return "https://dns.quad9.net/dns-query";
                default: return null;
            }
        }

        public static string Bootstrap(string provider)
        {
            switch (provider)
            {
                case "cloudflare": return "https://1.1.1.1/dns-query";
                case "google": return "https://8.8.8.8/dns-query";
                case "quad9": return "https://9.9.9.9/dns-query";
                default: return null;
            }
        }

        public static string Normalize(string provider) =>
            provider == "google" || provider == "quad9" || provider == "system" ? provider : "cloudflare";

        public static string Label(string provider)
        {
            switch (Normalize(provider))
            {
                case "google": return "Google";
                case "quad9": return "Quad9";
                case "system": return "System default";
                default: return "Cloudflare";
            }
        }
    }

    // Looks names up over DoH with an in-memory cache that honours the record's TTL
    sealed class DohResolver
    {
        sealed class Entry { public IPAddress[] Ips; public DateTime Expires; }

        readonly string[] endpoints;
        readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(6) };

        public const int MinTtl = 30, MaxTtl = 3600;
        public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;
        public Func<string, byte[], CancellationToken, Task<byte[]>> Send { get; set; }   // (endpoint, query) -> answer; tests answer without a network
        public int Lookups;                                                                // answers fetched, not served from the cache

        public DohResolver(params string[] endpoints) { this.endpoints = endpoints.Where(e => !string.IsNullOrEmpty(e)).ToArray(); }

        public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            if (IPAddress.TryParse(host, out var literal)) return new[] { literal };
            if (string.IsNullOrWhiteSpace(host)) throw new SocketException((int)SocketError.HostNotFound);
            if (cache.TryGetValue(host, out var hit) && hit.Expires > Now()) return hit.Ips;

            var ips = new List<IPAddress>();
            int ttl = int.MaxValue;
            Exception last = null;
            foreach (int type in new[] { 1, 28 })       // A, then AAAA
            {
                byte[] answer = null;
                foreach (var ep in endpoints)
                {
                    try { answer = await (Send ?? SendHttp)(ep, BuildQuery(host, type), ct).ConfigureAwait(false); if (answer != null) break; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { last = ex; }
                }
                if (answer == null) continue;
                var found = ParseAnswer(answer, out int minTtl);
                ips.AddRange(found);
                if (found.Count > 0) ttl = Math.Min(ttl, minTtl);
            }
            if (ips.Count == 0) throw last ?? new SocketException((int)SocketError.HostNotFound);
            Interlocked.Increment(ref Lookups);
            // IPv4 first: it is what most streams answer on
            var ordered = ips.OrderBy(i => i.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Distinct().ToArray();
            cache[host] = new Entry { Ips = ordered, Expires = Now().AddSeconds(Math.Max(MinTtl, Math.Min(MaxTtl, ttl == int.MaxValue ? MinTtl : ttl))) };
            return ordered;
        }

        static async Task<byte[]> SendHttp(string endpoint, byte[] query, CancellationToken ct)
        {
            string url = endpoint + (endpoint.Contains("?") ? "&" : "?") + "dns=" + Convert.ToBase64String(query).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Accept.ParseAdd("application/dns-message");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new HttpRequestException("DoH answered " + (int)resp.StatusCode);
                    return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        // ---------------------------------------------------------------- DNS wire format (pure, tested)
        public static byte[] BuildQuery(string host, int type)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 12);      // id 0 (cache friendly), recursion desired, one question
            foreach (var label in host.TrimEnd('.').Split('.'))
            {
                byte[] b = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(label));
                if (b.Length == 0 || b.Length > 63) throw new ArgumentException("bad host name");
                ms.WriteByte((byte)b.Length);
                ms.Write(b, 0, b.Length);
            }
            ms.WriteByte(0);
            ms.Write(new byte[] { (byte)(type >> 8), (byte)type, 0, 1 }, 0, 4);      // type, class IN
            return ms.ToArray();
        }

        // the addresses in an answer (A and AAAA, through CNAME chains) and the shortest TTL among them
        public static List<IPAddress> ParseAnswer(byte[] m, out int minTtl)
        {
            minTtl = int.MaxValue;
            var res = new List<IPAddress>();
            if (m == null || m.Length < 12 || (m[3] & 0x0F) != 0) return res;       // not an answer, or an error code (NXDOMAIN...)
            int qd = (m[4] << 8) | m[5], an = (m[6] << 8) | m[7], p = 12;
            for (int i = 0; i < qd; i++) { p = SkipName(m, p); p += 4; }
            for (int i = 0; i < an && p + 10 <= m.Length; i++)
            {
                p = SkipName(m, p);
                if (p + 10 > m.Length) break;
                int type = (m[p] << 8) | m[p + 1];
                int ttl = (m[p + 4] << 24) | (m[p + 5] << 16) | (m[p + 6] << 8) | m[p + 7];
                int len = (m[p + 8] << 8) | m[p + 9];
                p += 10;
                if (p + len > m.Length) break;
                if (type == 1 && len == 4 || type == 28 && len == 16)
                {
                    var ip = new byte[len];
                    Array.Copy(m, p, ip, 0, len);
                    res.Add(new IPAddress(ip));
                    minTtl = Math.Min(minTtl, ttl < 0 ? MaxTtl : ttl);
                }
                p += len;
            }
            return res;
        }

        static int SkipName(byte[] m, int p)
        {
            while (p < m.Length)
            {
                int len = m[p];
                if (len == 0) return p + 1;
                if ((len & 0xC0) == 0xC0) return p + 2;       // a pointer ends the name
                p += len + 1;
            }
            return p;
        }
    }

    // A proxy on 127.0.0.1 for Blend's own web requests: it finds the address with DoH (system DNS if DoH fails) and carries the bytes.
    sealed class DohProxy : IDisposable
    {
        readonly TcpListener listener;
        readonly DohResolver resolver;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        public int Port { get; }
        public int Served;
        public bool AllowPrivate { get; set; }          // tests only: the target is on this machine

        public DohProxy(DohResolver resolver)
        {
            this.resolver = resolver;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        async Task AcceptLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => Handle(c));
            }
        }

        // only the outside world: this proxy is not a way into the user's own machine or network
        public static bool IsPrivate(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            var b = ip.GetAddressBytes();
            if (b.Length == 16) return (b[0] & 0xFE) == 0xFC;                                    // fc00::/7
            return b[0] == 10 || b[0] == 127 || b[0] == 0 || b[0] == 169 && b[1] == 254 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] <= 31;
        }

        async Task<TcpClient> ConnectAsync(string host, int port)
        {
            IPAddress[] ips;
            try { ips = await resolver.ResolveAsync(host, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { ips = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false); }      // DoH could not answer: the system's DNS is the fallback
            Exception last = null;
            foreach (var ip in ips)
            {
                if (!AllowPrivate && IsPrivate(ip)) { last = new InvalidOperationException("refused: private address"); continue; }
                var t = new TcpClient(ip.AddressFamily) { NoDelay = true };
                try
                {
                    var connect = t.ConnectAsync(ip, port);
                    if (await Task.WhenAny(connect, Task.Delay(8000)).ConfigureAwait(false) != connect) { t.Close(); last = new TimeoutException(); continue; }
                    await connect.ConfigureAwait(false);
                    return t;
                }
                catch (Exception ex) { last = ex; t.Close(); }
            }
            throw last ?? new SocketException((int)SocketError.HostNotFound);
        }

        async Task Handle(TcpClient client)
        {
            TcpClient upstream = null;
            try
            {
                client.NoDelay = true;
                var cs = client.GetStream();
                // the request head, up to the blank line (and anything after it that came in the same read)
                var buf = new byte[16384];
                int n = 0, headEnd = -1;
                while (headEnd < 0 && n < buf.Length)
                {
                    int r = await cs.ReadAsync(buf, n, buf.Length - n, cts.Token).ConfigureAwait(false);
                    if (r <= 0) return;
                    n += r;
                    headEnd = IndexOfHeadEnd(buf, n);
                }
                if (headEnd < 0) { await Reply(cs, "431 Request Header Fields Too Large"); return; }
                string head = Encoding.ASCII.GetString(buf, 0, headEnd);
                string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] first = lines[0].Split(' ');
                if (first.Length < 3) { await Reply(cs, "400 Bad Request"); return; }

                if (first[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SplitHostPort(first[1], 443, out string h, out int p)) { await Reply(cs, "400 Bad Request"); return; }
                    try { upstream = await ConnectAsync(h, p).ConfigureAwait(false); }
                    catch { await Reply(cs, "502 Bad Gateway"); return; }
                    var ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    await cs.WriteAsync(ok, 0, ok.Length).ConfigureAwait(false);
                    if (n > headEnd + 4) await upstream.GetStream().WriteAsync(buf, headEnd + 4, n - headEnd - 4).ConfigureAwait(false);
                }
                else
                {
                    // a plain http request: "GET http://host/path" becomes "GET /path" for the site, and it is closed after one answer
                    if (!Uri.TryCreate(first[1], UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp) { await Reply(cs, "400 Bad Request"); return; }
                    try { upstream = await ConnectAsync(u.Host, u.Port).ConfigureAwait(false); }
                    catch { await Reply(cs, "502 Bad Gateway"); return; }
                    var sb = new StringBuilder();
                    sb.Append(first[0]).Append(' ').Append(u.PathAndQuery).Append(' ').Append(first[2]).Append("\r\n");
                    bool hasHost = false;
                    foreach (var line in lines.Skip(1))
                    {
                        if (line.Length == 0 || line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                        if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) hasHost = true;
                        sb.Append(line).Append("\r\n");
                    }
                    if (!hasHost) sb.Append("Host: ").Append(u.Authority).Append("\r\n");
                    sb.Append("Connection: close\r\n\r\n");
                    var outHead = Encoding.ASCII.GetBytes(sb.ToString());
                    var us = upstream.GetStream();
                    await us.WriteAsync(outHead, 0, outHead.Length).ConfigureAwait(false);
                    if (n > headEnd + 4) await us.WriteAsync(buf, headEnd + 4, n - headEnd - 4).ConfigureAwait(false);
                }
                Interlocked.Increment(ref Served);
                var up = upstream.GetStream();
                await Task.WhenAny(Pump(cs, up), Pump(up, cs)).ConfigureAwait(false);
            }
            catch { }
            finally
            {
                try { upstream?.Close(); } catch { }
                try { client.Close(); } catch { }
            }
        }

        async Task Pump(Stream from, Stream to)
        {
            var buf = new byte[32768];
            try
            {
                int r;
                while ((r = await from.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false)) > 0)
                    await to.WriteAsync(buf, 0, r, cts.Token).ConfigureAwait(false);
            }
            catch { }
        }

        static async Task Reply(Stream s, string status)
        {
            var b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { await s.WriteAsync(b, 0, b.Length).ConfigureAwait(false); } catch { }
        }

        static int IndexOfHeadEnd(byte[] b, int n)
        {
            for (int i = 0; i + 3 < n; i++)
                if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
            return -1;
        }

        public static bool SplitHostPort(string s, int defaultPort, out string host, out int port)
        {
            host = s; port = defaultPort;
            if (string.IsNullOrEmpty(s)) return false;
            int colon = s.LastIndexOf(':');
            if (s.StartsWith("[")) { int end = s.IndexOf(']'); if (end < 0) return false; host = s.Substring(1, end - 1); colon = s.IndexOf(':', end); }
            else if (colon >= 0 && s.IndexOf(':') == colon) host = s.Substring(0, colon);
            else colon = -1;
            if (colon >= 0 && !(int.TryParse(s.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) && port > 0 && port < 65536)) return false;
            return host.Length > 0;
        }

        public void Dispose()
        {
            try { cts.Cancel(); } catch { }
            try { listener.Stop(); } catch { }
            cts.Dispose();
        }
    }

    // Turns DoH on and off from Settings
    static class Doh
    {
        static DohProxy proxy;
        static string provider;
        static IWebProxy original;
        static bool haveOriginal;

        public static bool Active => proxy != null;
        public static string ProxyUrl => proxy == null ? null : "http://127.0.0.1:" + proxy.Port.ToString(CultureInfo.InvariantCulture);

        // The WebView2 setting for the user's choice: secure (this provider) or automatic (Windows' own DNS, with the browser's usual upgrade)
        public static void WebViewMode(Settings st, out string mode, out string templates)
        {
            string t = st.DohEnabled ? DohProviders.Template(DohProviders.Normalize(st.DohProvider)) : null;
            mode = t != null ? "secure" : "automatic";
            templates = t ?? "";
        }

        // Starts, changes or stops the proxy to match Settings. True when something changed.
        public static bool Apply(Settings st)
        {
            string want = st.DohEnabled && DohProviders.Template(DohProviders.Normalize(st.DohProvider)) != null ? DohProviders.Normalize(st.DohProvider) : null;
            if (want == provider && (want == null) == (proxy == null)) return false;
            Stop();
            provider = want;
            if (want == null) return true;
            try
            {
                // someone who already uses a proxy keeps theirs: Blend does not replace it
                var sys = WebRequest.GetSystemWebProxy();
                var probe = new Uri("https://example.test/");
                if (sys != null && sys.GetProxy(probe) != probe) { Log.Note("DoH skipped: a system proxy is set"); provider = null; return true; }
                proxy = new DohProxy(new DohResolver(DohProviders.Template(want), DohProviders.Bootstrap(want)));
                if (!haveOriginal) { original = WebRequest.DefaultWebProxy; haveOriginal = true; }
                WebRequest.DefaultWebProxy = new WebProxy(ProxyUrl)
                {
                    BypassProxyOnLocal = true,
                    BypassList = new[] { @"^(localhost|\[?::1\]?|127\..*|10\..*|192\.168\..*|172\.(1[6-9]|2\d|3[01])\..*|169\.254\..*)$" },
                };
            }
            catch (Exception ex) { Log.Crash(ex); Stop(); provider = null; }
            return true;
        }

        static void Stop()
        {
            if (haveOriginal) { try { WebRequest.DefaultWebProxy = original; } catch { } }
            var p = proxy;
            proxy = null;
            p?.Dispose();
        }

        // true when Windows can't find the name (so mpv, which uses it, would fail to open the stream)
        public static async Task<bool> SystemDnsFailsAsync(string host)
        {
            if (string.IsNullOrEmpty(host) || IPAddress.TryParse(host, out _)) return false;
            try
            {
                var t = Dns.GetHostAddressesAsync(host);
                if (await Task.WhenAny(t, Task.Delay(4000)).ConfigureAwait(false) != t) return true;
                return (await t.ConfigureAwait(false)).Length == 0;
            }
            catch { return true; }
        }
    }

    // The WebView2 profile's own DoH setting lives in its "Local State" file: set it before the browser starts
    static class DohLocalState
    {
        // false when the file exists but isn't readable JSON (left exactly as it is)
        public static bool Apply(string userDataFolder, string mode, string templates)
        {
            try
            {
                string dir = Path.Combine(userDataFolder, "EBWebView");
                string file = Path.Combine(dir, "Local State");
                Directory.CreateDirectory(dir);
                var root = new Dictionary<string, object>();
                if (File.Exists(file))
                {
                    string text = File.ReadAllText(file, Encoding.UTF8);
                    if (text.Trim().Length > 0)
                    {
                        root = MiniJson.Parse(text) as Dictionary<string, object>;
                        if (root == null) return false;
                    }
                }
                root["dns_over_https"] = new Dictionary<string, object> { ["mode"] = mode, ["templates"] = templates ?? "" };
                string tmp = file + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                var sb = new StringBuilder();
                Write(sb, root);
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
                return true;
            }
            catch { return false; }
        }

        static void Write(StringBuilder sb, object v)
        {
            if (v == null) sb.Append("null");
            else if (v is bool b) sb.Append(b ? "true" : "false");
            else if (v is double d) sb.Append(d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture));
            else if (v is string s) WriteString(sb, s);
            else if (v is Dictionary<string, object> o)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in o) { if (!first) sb.Append(','); first = false; WriteString(sb, kv.Key); sb.Append(':'); Write(sb, kv.Value); }
                sb.Append('}');
            }
            else if (v is List<object> a)
            {
                sb.Append('[');
                for (int i = 0; i < a.Count; i++) { if (i > 0) sb.Append(','); Write(sb, a[i]); }
                sb.Append(']');
            }
            else WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append('"');
        }
    }
}
