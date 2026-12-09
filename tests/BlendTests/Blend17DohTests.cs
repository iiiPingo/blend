using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // 1.7.0: built-in encrypted DNS (DoH)
    static partial class Test
    {
        // a DNS answer for "site.example.test": a CNAME (name compressed to a pointer), an A record and an AAAA record
        static byte[] DnsAnswer(int rcode, params (int type, int ttl, byte[] data)[] records)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0, 0, 0x81, (byte)(0x80 | rcode), 0, 1, 0, (byte)records.Length, 0, 0, 0, 0 }, 0, 12);
            foreach (var label in "site.example.test".Split('.')) { ms.WriteByte((byte)label.Length); var b = Encoding.ASCII.GetBytes(label); ms.Write(b, 0, b.Length); }
            ms.Write(new byte[] { 0, 0, 1, 0, 1 }, 0, 5);
            foreach (var r in records)
            {
                ms.Write(new byte[] { 0xC0, 12, (byte)(r.type >> 8), (byte)r.type, 0, 1, (byte)(r.ttl >> 24), (byte)(r.ttl >> 16), (byte)(r.ttl >> 8), (byte)r.ttl, 0, (byte)r.data.Length }, 0, 12);
                ms.Write(r.data, 0, r.data.Length);
            }
            return ms.ToArray();
        }

        static void Blend17Doh_()
        {
            // providers
            Eq("https://cloudflare-dns.com/dns-query", DohProviders.Template("cloudflare"), "Cloudflare's endpoint");
            Eq("https://dns.google/dns-query", DohProviders.Template("google"), "Google's endpoint");
            Eq("https://dns.quad9.net/dns-query", DohProviders.Template("quad9"), "Quad9's endpoint");
            Eq(null, DohProviders.Template("system"), "System default has no endpoint");
            Eq("cloudflare", DohProviders.Normalize("nonsense"), "an unknown provider reads as Cloudflare");
            Eq("system", DohProviders.Normalize("system"), "System stays System");

            // settings: off by default (opt-in), saved and read back
            string f = Path.Combine(sandbox, "doh.ini");
            var st = new Settings();
            Ok(!st.DohEnabled && st.DohProvider == "cloudflare", "encrypted DNS starts off, with Cloudflare ready as the choice");
            Ok(!Doh.Apply(st) || !Doh.Active, "with encrypted DNS off, no relay is started");
            Ok(!Doh.Active && Doh.ProxyUrl == null, "with encrypted DNS off, nothing listens on a port");
            st.Save(f);
            string text = File.ReadAllText(f);
            Ok(text.Contains("doh=0") && text.Contains("dohprovider=cloudflare"), "both settings are written");
            File.WriteAllText(f, "theme=dark\r\n");
            Ok(!Settings.Load(f).DohEnabled, "a settings file with no doh line reads as off");
            File.WriteAllText(f, "doh=1\r\n");
            Ok(Settings.Load(f).DohEnabled, "doh=1 (the user turned it on) reads as on");
            st.DohEnabled = true; st.Save(f);
            st.DohEnabled = false; st.DohProvider = "quad9"; st.Save(f);
            var back = Settings.Load(f);
            Ok(!back.DohEnabled && back.DohProvider == "quad9", "a changed choice is read back");
            File.WriteAllText(f, "doh=1\r\ndohprovider=nonsense\r\n");
            Ok(Settings.Load(f).DohEnabled && Settings.Load(f).DohProvider == "cloudflare", "a bad provider reads as Cloudflare, and DoH stays on");

            // the browser's setting for each choice
            Doh.WebViewMode(new Settings { DohEnabled = true, DohProvider = "google" }, out string mode, out string tpl);
            Ok(mode == "secure" && tpl == "https://dns.google/dns-query", "on + Google: secure with Google's template");
            Doh.WebViewMode(new Settings { DohEnabled = true, DohProvider = "system" }, out mode, out tpl);
            Ok(mode == "automatic" && tpl == "", "System default: automatic");
            Doh.WebViewMode(new Settings { DohEnabled = false, DohProvider = "quad9" }, out mode, out tpl);
            Ok(mode == "automatic" && tpl == "", "switched off: automatic");

            // crash.log never gets a subtitle's web address
            SubtitleFiles.DirOverride = Path.Combine(sandbox, "subs-log");
            SubtitleFiles.FetchOverride = (u, h, c) => System.Threading.Tasks.Task.FromResult(System.Text.Encoding.UTF8.GetBytes("<!doctype html><p>blocked</p>"));
            try
            {
                var subs = new System.Collections.Generic.List<SourceSubtitle> { new SourceSubtitle { Url = "https://secret-sub.test/ep1.vtt" } };
                SubtitleFiles.PrefetchAsync(subs, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                string log = File.Exists(Paths.CrashLog) ? File.ReadAllText(Paths.CrashLog) : "";
                Ok(log.Contains("skipped a subtitle"), "the skipped subtitle is still noted");
                Ok(!log.Contains("secret-sub.test"), "its web address is not written to crash.log");
            }
            finally { SubtitleFiles.DirOverride = null; SubtitleFiles.FetchOverride = null; }

            // wire format
            byte[] q = DohResolver.BuildQuery("site.example.test", 28);
            Eq("0,0,1,0,0,1,0,0,0,0,0,0,4,115,105,116,101,7,101,120,97,109,112,108,101,4,116,101,115,116,0,0,28,0,1", string.Join(",", q), "a query: id 0, recursion, the name in labels, type AAAA, class IN");
            var ans = DnsAnswer(0, (5, 300, new byte[] { 0 }), (1, 120, new byte[] { 93, 184, 216, 34 }), (28, 60, new byte[] { 0x20, 1, 0xd, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }));
            var ips = DohResolver.ParseAnswer(ans, out int minTtl);
            Eq("93.184.216.34|2001:db8::1", string.Join("|", ips.Select(x => x.ToString())), "A and AAAA records are read, a CNAME skipped, names through pointers");
            Eq(60, minTtl, "the shortest TTL wins");
            Eq(0, DohResolver.ParseAnswer(DnsAnswer(3), out _).Count, "NXDOMAIN gives nothing");
            Eq(0, DohResolver.ParseAnswer(new byte[] { 1, 2, 3 }, out _).Count, "garbage gives nothing");

            // resolver: cache, expiry, second endpoint, literals, failure
            var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            var asked = new List<string>();
            var r = new DohResolver("https://one.example.test/dns-query", "https://two.example.test/dns-query") { Now = () => now };
            r.Send = (ep, query, ct) =>
            {
                asked.Add(ep + "#" + query[query.Length - 3]);       // which endpoint, which type
                if (ep.Contains("one")) throw new HttpRequestExceptionLike();
                return Task.FromResult(query[query.Length - 3] == 1
                    ? DnsAnswer(0, (1, 100, new byte[] { 203, 0, 113, 7 }))
                    : DnsAnswer(0, (28, 100, new byte[] { 0x20, 1, 0xd, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2 })));
            };
            var got = r.ResolveAsync("Site.Example.Test", CancellationToken.None).GetAwaiter().GetResult();
            Eq("203.0.113.7|2001:db8::2", string.Join("|", got.Select(x => x.ToString())), "an address is found, IPv4 first");
            Ok(asked.Contains("https://two.example.test/dns-query#1") && asked.Contains("https://one.example.test/dns-query#1"), "the second endpoint answers when the first fails");
            int calls = asked.Count;
            r.ResolveAsync("site.example.test", CancellationToken.None).GetAwaiter().GetResult();
            Eq(calls, asked.Count, "a second look-up inside the TTL comes from the cache (name case ignored)");
            Eq(1, r.Lookups, "one real look-up");
            now = now.AddSeconds(99);
            r.ResolveAsync("site.example.test", CancellationToken.None).GetAwaiter().GetResult();
            Eq(calls, asked.Count, "still cached just under the TTL");
            now = now.AddSeconds(2);
            r.ResolveAsync("site.example.test", CancellationToken.None).GetAwaiter().GetResult();
            Ok(asked.Count > calls && r.Lookups == 2, "after the TTL it asks again");
            Eq("203.0.113.9", string.Join("|", r.ResolveAsync("203.0.113.9", CancellationToken.None).GetAwaiter().GetResult().Select(x => x.ToString())), "an IP address is returned as it is");
            Eq(2, r.Lookups, "without any query");

            var fail = new DohResolver("https://x.example.test/dns-query") { Send = (ep, qq, ct) => Task.FromResult(DnsAnswer(3)) };
            bool threw = false;
            try { fail.ResolveAsync("nothing.example.test", CancellationToken.None).GetAwaiter().GetResult(); } catch (SocketException) { threw = true; }
            Ok(threw, "a name that does not exist is an error, not an empty answer");
            var shortTtl = new DohResolver("https://x.example.test/dns-query") { Now = () => now, Send = (ep, qq, ct) => Task.FromResult(qq[qq.Length - 3] == 1 ? DnsAnswer(0, (1, 1, new byte[] { 1, 2, 3, 4 })) : DnsAnswer(0)) };
            shortTtl.ResolveAsync("a.example.test", CancellationToken.None).GetAwaiter().GetResult();
            now = now.AddSeconds(29);
            shortTtl.ResolveAsync("a.example.test", CancellationToken.None).GetAwaiter().GetResult();
            Eq(1, shortTtl.Lookups, "a tiny TTL is held for at least 30 seconds");

            // the proxy never opens the user's own machine or network
            foreach (var p in new[] { "127.0.0.1", "10.1.2.3", "192.168.0.5", "172.16.0.1", "172.31.255.1", "169.254.1.1", "0.0.0.0", "::1", "fe80::1", "fd00::1" })
                Ok(DohProxy.IsPrivate(IPAddress.Parse(p)), p + " is private");
            foreach (var p in new[] { "93.184.216.34", "172.32.0.1", "172.15.0.1", "2001:db8::1", "8.8.8.8" })
                Ok(!DohProxy.IsPrivate(IPAddress.Parse(p)), p + " is public");
            Ok(DohProxy.SplitHostPort("a.example.test:8443", 443, out string h, out int port) && h == "a.example.test" && port == 8443, "host:port splits");
            Ok(DohProxy.SplitHostPort("a.example.test", 443, out h, out port) && port == 443, "no port: the default");
            Ok(DohProxy.SplitHostPort("[2001:db8::1]:444", 443, out h, out port) && h == "2001:db8::1" && port == 444, "an IPv6 literal splits");
            Ok(!DohProxy.SplitHostPort("a.example.test:99999", 443, out _, out _) && !DohProxy.SplitHostPort("", 443, out _, out _), "bad ports and empty names are refused");

            // the browser profile's Local State: merged, never clobbered
            string prof = Path.Combine(sandbox, "webview-profile");
            string ls = Path.Combine(prof, "EBWebView", "Local State");
            Directory.CreateDirectory(Path.GetDirectoryName(ls));
            File.WriteAllText(ls, "{\"browser\":{\"enabled_labs_experiments\":[\"a@1\",\"b@2\"],\"count\":3,\"ratio\":0.5,\"on\":true},\"dns_over_https\":{\"mode\":\"off\"},\"name\":\"café \\\"x\\\"\"}");
            Ok(DohLocalState.Apply(prof, "secure", "https://dns.google/dns-query"), "Local State is updated");
            var root = MiniJson.Parse(File.ReadAllText(ls)) as Dictionary<string, object>;
            var doh = MiniJson.Obj(root, "dns_over_https");
            Ok(MiniJson.Str(doh, "mode") == "secure" && MiniJson.Str(doh, "templates") == "https://dns.google/dns-query", "dns_over_https gets the mode and template");
            var browser = MiniJson.Obj(root, "browser");
            Ok(MiniJson.Arr(browser, "enabled_labs_experiments").Count == 2 && MiniJson.Num(browser, "count") == 3 && MiniJson.Num(browser, "ratio") == 0.5 && MiniJson.Bool(browser, "on"), "everything else in the file is kept");
            Eq("café \"x\"", MiniJson.Str(root, "name"), "text with quotes and accents survives");
            Ok(DohLocalState.Apply(prof, "automatic", "") && MiniJson.Str(MiniJson.Obj(MiniJson.Parse(File.ReadAllText(ls)) as Dictionary<string, object>, "dns_over_https"), "mode") == "automatic", "it can be switched to automatic");
            string fresh = Path.Combine(sandbox, "webview-fresh");
            Ok(DohLocalState.Apply(fresh, "secure", "https://dns.quad9.net/dns-query") && File.Exists(Path.Combine(fresh, "EBWebView", "Local State")), "a new profile gets the file");
            File.WriteAllText(ls, "this is not json {");
            Ok(!DohLocalState.Apply(prof, "secure", "x") && File.ReadAllText(ls) == "this is not json {", "a file that can't be read is left exactly as it is");
        }

        sealed class HttpRequestExceptionLike : Exception { }

        // an echo server and a one-answer web server on this machine, reached by name through the proxy
        static void Blend17DohProxy_()
        {
            var echo = new TcpListener(IPAddress.Loopback, 0);
            echo.Start();
            int echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
            Task.Run(async () =>
            {
                try
                {
                    using (var c = await echo.AcceptTcpClientAsync())
                    {
                        var s = c.GetStream(); var buf = new byte[64]; int n;
                        while ((n = await s.ReadAsync(buf, 0, buf.Length)) > 0) await s.WriteAsync(Encoding.ASCII.GetBytes("echo:" + Encoding.ASCII.GetString(buf, 0, n)), 0, n + 5);
                    }
                }
                catch { }
            });
            var web = new HttpListener();
            int webPort = 19000 + new Random().Next(900);
            web.Prefixes.Add("http://127.0.0.1:" + webPort + "/");
            web.Start();
            string seenPath = null, seenHost = null, seenProxyHeader = "none";
            Task.Run(async () =>
            {
                try
                {
                    var c = await web.GetContextAsync();
                    seenPath = c.Request.Url.PathAndQuery; seenHost = c.Request.Headers["Host"]; seenProxyHeader = c.Request.Headers["Proxy-Connection"] ?? "none";
                    var body = Encoding.ASCII.GetBytes("page body");
                    c.Response.OutputStream.Write(body, 0, body.Length);
                    c.Response.Close();
                }
                catch { }
            });

            var resolver = new DohResolver("https://x.example.test/dns-query")
            {
                Send = (ep, query, ct) => Task.FromResult(query[query.Length - 3] == 1 ? DnsAnswer(0, (1, 60, new byte[] { 127, 0, 0, 1 })) : DnsAnswer(0)),
            };
            using (var proxy = new DohProxy(resolver) { AllowPrivate = true })
            {
                // CONNECT: the tunnel carries bytes both ways, to the address DoH gave
                using (var c = new TcpClient("127.0.0.1", proxy.Port))
                {
                    var s = c.GetStream();
                    s.ReadTimeout = 8000;
                    var req = Encoding.ASCII.GetBytes("CONNECT site.example.test:" + echoPort + " HTTP/1.1\r\nHost: site.example.test\r\n\r\n");
                    s.Write(req, 0, req.Length);
                    string reply = ReadUntil(s, "\r\n\r\n");
                    Ok(reply.StartsWith("HTTP/1.1 200"), "CONNECT is answered 200");
                    s.Write(Encoding.ASCII.GetBytes("hello"), 0, 5);
                    var buf = new byte[32]; int n = s.Read(buf, 0, buf.Length);
                    Eq("echo:hello", Encoding.ASCII.GetString(buf, 0, n), "bytes go through the tunnel and come back");
                }
                Eq(1, resolver.Lookups, "the name was looked up over DoH");

                // a plain http request is forwarded in its normal form
                using (var c = new TcpClient("127.0.0.1", proxy.Port))
                {
                    var s = c.GetStream();
                    s.ReadTimeout = 8000;
                    var req = Encoding.ASCII.GetBytes("GET http://site.example.test:" + webPort + "/a/b?x=1 HTTP/1.1\r\nHost: site.example.test:" + webPort + "\r\nProxy-Connection: keep-alive\r\n\r\n");
                    s.Write(req, 0, req.Length);
                    string all = ReadAll(s);
                    Ok(all.StartsWith("HTTP/1.1 200") && all.Contains("page body"), "a plain http page comes back");
                    Eq("/a/b?x=1", seenPath, "the site is asked for the path, not the whole address");
                    Eq("site.example.test:" + webPort, seenHost, "with its own Host");
                    Eq("none", seenProxyHeader, "and without the proxy's headers");
                }
            }

            // a name that resolves to this machine is refused when the proxy is a real one
            using (var proxy = new DohProxy(resolver))
            using (var c = new TcpClient("127.0.0.1", proxy.Port))
            {
                var s = c.GetStream();
                s.ReadTimeout = 8000;
                var req = Encoding.ASCII.GetBytes("CONNECT site.example.test:" + echoPort + " HTTP/1.1\r\n\r\n");
                s.Write(req, 0, req.Length);
                Ok(ReadUntil(s, "\r\n\r\n").StartsWith("HTTP/1.1 502"), "a private address is refused");
                using (var c2 = new TcpClient("127.0.0.1", proxy.Port))
                {
                    var s2 = c2.GetStream();
                    s2.ReadTimeout = 8000;
                    var bad = Encoding.ASCII.GetBytes("GARBAGE\r\n\r\n");
                    s2.Write(bad, 0, bad.Length);
                    Ok(ReadUntil(s2, "\r\n\r\n").StartsWith("HTTP/1.1 400"), "a bad request is answered 400");
                }
            }
            echo.Stop();
            web.Stop();
        }

        static string ReadUntil(Stream s, string marker)
        {
            var sb = new StringBuilder(); var one = new byte[1];
            while (!sb.ToString().EndsWith(marker) && s.Read(one, 0, 1) == 1) sb.Append((char)one[0]);
            return sb.ToString();
        }

        static string ReadAll(Stream s)
        {
            var sb = new StringBuilder(); var buf = new byte[1024]; int n;
            try { while ((n = s.Read(buf, 0, buf.Length)) > 0) sb.Append(Encoding.ASCII.GetString(buf, 0, n)); } catch { }
            return sb.ToString();
        }

        static void Blend17DohWindow_()
        {
            // mpv is pointed at the local proxy only when Windows can't find the video's host
            var def = ExampleSource("example", "Example", "en");
            var anime = new SourceAnime { Title = "Show", Link = "https://example.test/show/1" };
            var eps = new List<SourceEpisode> { new SourceEpisode { Number = 1, Link = "https://example.test/watch/1" } };
            var fetch = new FakeFetcher { Stream = u => new SourceStream { Url = "https://blocked-host.example.test/v.m3u8" } };
            var fp = new FakePlayer();
            using (var f = new MainForm(new Settings { Streaming = true }, null) { PlayerFactory = _ => fp, SourceFetcherFactory = () => fetch })
            {
                f.Show();
                Pump(60);
                var asked = new List<string>();
                f.DnsFailsForTest = host => { asked.Add(host); return Task.FromResult(false); };
                f.PlaySourceAsync(new SourcePlay { Def = def, Anime = anime, Episodes = eps, Index = 0 }).GetAwaiter().GetResult();
                Pump(60);
                Eq("blocked-host.example.test", string.Join(",", asked), "the video's host is checked");
                Ok(string.IsNullOrEmpty(fp.Get("http-proxy")), "Windows finds it: no relay");
                Eq("https://blocked-host.example.test/v.m3u8", fp.State.Path, "and it plays");

                f.DnsFailsForTest = host => Task.FromResult(true);
                f.PlaySourceAsync(new SourcePlay { Def = def, Anime = anime, Episodes = eps, Index = 0 }).GetAwaiter().GetResult();
                Pump(60);
                Ok((fp.Get("http-proxy") ?? "").StartsWith("http://127.0.0.1:"), "Windows can't find it: mpv fetches through the local proxy (mpv's http-proxy option)");
                Eq("https://blocked-host.example.test/v.m3u8", fp.State.Path, "the address itself is unchanged");

                string local = Path.Combine(sandbox, "after-relay.mkv");
                File.WriteAllBytes(local, new byte[16]);
                f.Open(local); Pump(60);
                Ok(fp.Get("http-proxy") == "", "a local video does not keep the relay");
            }
        }
    }
}
