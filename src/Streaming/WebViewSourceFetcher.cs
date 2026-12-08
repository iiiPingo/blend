using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Blend
{
    // The browser behind the Sources tab: one hidden WebView2 with its own profile folder, created the first time a source is used.
    // It only loads the page, runs Blend's fixed reading script (selectors go in as data), clicks the source's listed steps, and
    // watches for the stream address. It never fills a form, solves a check or follows a pop-up: a challenge page is simply shown
    // to the user, who passes it themselves.
    // This is the only file that touches WebView2. Nothing in the test suite creates one.
    sealed class WebViewSourceFetcher : ISourceFetcher
    {
        const int NavigateMs = 30000, ChallengeMs = 180000, StreamWaitMs = 25000;
        const int SilentChallengeMs = 5000, ReadPollMs = 250, ReadWaitMs = 5000;     // the site's own check (or redirect) gets 5 s to clear before the window opens; results are polled every 250 ms for 5 s
        const int HostW = 1280, HostH = 800, OffScreen = -20000;                     // the browser window's size, and where it waits while hidden

        // Does the page show a bot or script check (or the redirect after one) right now? (Looked at only; Blend never answers one.) A plain synchronous expression.
        internal const string ChallengeScript = "(function(){try{return /just a moment|redirecting|checking your browser/i.test(document.title||'')||!!document.querySelector('#challenge-running,#cf-wrapper,#ddg-challenge,iframe[src*=\"challenges.cloudflare.com\"]');}catch(e){return false;}})()";

        // the script that reads a page. Selectors arrive as JSON data in "a"; nothing from a source is ever run as code.
        const string ReadScript = @"(function(a){
  function abs(u){ try { return new URL(u, document.baseURI).href; } catch(e) { return ''; } }
  function pick(root, spec){
    if (!spec) return '';
    var at = spec.lastIndexOf('@'), sel = spec, attr = '';
    if (at > 0 && /^[A-Za-z_:][-A-Za-z0-9_:.]*$/.test(spec.slice(at + 1))) { sel = spec.slice(0, at); attr = spec.slice(at + 1); }
    var el = null;
    try { el = root.matches && root.matches(sel) ? root : root.querySelector(sel); } catch(e) {}
    if (!el) return '';
    var v = attr ? (el.getAttribute(attr) || '') : (el.textContent || '');
    if (attr === 'href' || attr === 'src' || attr === 'data-src' || attr === 'data-original' || attr === 'poster') v = abs(v);
    return v.trim();
  }
  var out = { rows: [], next: '', page: {}, count: 0, title: '', url: '', err: '', text: '' };
  try {
    out.title = document.title || '';
    out.url = location.href;
    var items = [];
    try { items = document.querySelectorAll(a.item); } catch(e) { out.err = 'selector: ' + (e && e.message ? e.message : e); }
    out.count = items.length;
    if (!items.length) out.text = (document.body ? document.body.innerText : '').slice(0, 400);
    for (var i = 0; i < items.length && i < 500; i++) {
      var r = {};
      for (var k in a.fields) r[k] = pick(items[i], a.fields[k]);
      out.rows.push(r);
    }
    for (var k in a.page) out.page[k] = pick(document, a.page[k]);
    if (a.next) out.next = pick(document, a.next);
  } catch(e) { out.err = String(e && e.message ? e.message : e); }
  return JSON.stringify(out);
})";

        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);     // one page at a time
        Form host;
        WebView2 view;
        CoreWebView2Environment env;
        SourceDef current;
        TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs> navigated;
        TaskCompletionSource<SourceStream> sniffing;
        IList<string> sniffPatterns = new string[0];
        bool disposed;

        public Action<string> Notice { get; set; }                  // a short message for the user ("pass the check in the window")
        public string DohMode { get; set; }                         // "secure" or "automatic" (see Doh.WebViewMode); empty leaves the profile alone
        public string DohTemplates { get; set; }
        async Task EnsureAsync()
        {
            if (view != null) return;
            host = new HostForm { Text = "Sources", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Bounds = ParkedBounds(), FormBorderStyle = FormBorderStyle.SizableToolWindow };
            host.FormClosing += (o, e) => { if (!disposed) { e.Cancel = true; HideHost(); } };     // closing it only parks it
            view = new WebView2 { Dock = DockStyle.Fill };
            host.Controls.Add(view);
            // A real desktop-sized window that is shown but parked far off-screen, not a hidden or zero-sized one: pages only run
            // their lazy scripts (IntersectionObserver and the like) when the browser believes it is on screen.
            host.Show();
            try
            {
                Directory.CreateDirectory(Paths.WebView);
                // the browser's DNS-over-HTTPS choice is a setting in its profile, read when it starts
                if (!string.IsNullOrEmpty(DohMode)) DohLocalState.Apply(Paths.WebView, DohMode, DohTemplates);
                env = await CoreWebView2Environment.CreateAsync(null, Paths.WebView);
                await view.EnsureCoreWebView2Async(env);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                TearDown();
                throw new SourceException("The WebView2 runtime isn't installed, so Sources can't open pages. Install \"Microsoft Edge WebView2 Runtime\" and try again.");
            }
            catch (Exception ex) when (!(ex is SourceException))
            {
                TearDown();
                throw new SourceException("Couldn't start the browser for Sources: " + ex.Message);
            }
            var core = view.CoreWebView2;
            core.NewWindowRequested += (o, e) => e.Handled = true;                       // no pop-ups
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationCompleted += (o, e) => navigated?.TrySetResult(e);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnRequest;
            core.WebResourceResponseReceived += OnResponse;
        }

        void OnRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var def = current;
            if (def == null) return;
            string uri = e.Request.Uri;
            Uri u;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out u)) return;
            string h = u.Host.ToLowerInvariant();
            if (def.BlockHosts.Any(b => h == b || h.EndsWith("." + b)))
            {
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
                return;
            }
            // the source's headers go on page loads only: the page's own XHR/fetch calls keep the headers (CSRF tokens and so on) the site's script set
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document
                && Uri.TryCreate(def.BaseUrl, UriKind.Absolute, out var b2) && string.Equals(u.Host, b2.Host, StringComparison.OrdinalIgnoreCase))
                foreach (var kv in def.Headers) e.Request.Headers.SetHeader(kv.Key, kv.Value);
            TryCapture(uri, e.Request.Headers);
        }

        // a video element's own request is not always shown to OnRequest: the finished response is
        void OnResponse(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (current == null) return;
            TryCapture(e.Request.Uri, e.Request.Headers);
        }

        void TryCapture(string uri, IEnumerable<KeyValuePair<string, string>> headers)
        {
            var sn = sniffing;
            if (sn == null || sn.Task.IsCompleted || !sniffPatterns.Any(p => uri.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)) return;
            var s = new SourceStream { Url = uri };
            try
            {
                // read by walking the list: asking for a header the request doesn't have throws
                foreach (var h in headers)
                    if (h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                        if (!string.IsNullOrEmpty(h.Value)) s.Headers[h.Key] = h.Value;
            }
            catch { }
            if (!s.Headers.ContainsKey("User-Agent")) s.Headers["User-Agent"] = view.CoreWebView2.Settings.UserAgent;
            sn.TrySetResult(s);
        }

        // Blend's fixed script: the address a <video> on the page is playing (not blob: or data:)
        const string VideoScript = "(function(){var v=document.querySelector('video');if(!v)return '';var u=v.currentSrc||v.src||'';if(!u){var s=v.querySelector('source');u=s?s.src:'';}return /^https?:/i.test(u)?u:'';})()";

        // loads the page; a refusal (403, 429, 503) shows the window so the user can pass the site's check, then it hides again
        async Task NavigateAsync(string url, CancellationToken ct)
        {
            await EnsureAsync();
            navigated = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>();
            view.CoreWebView2.Navigate(url);
            var done = await WaitAsync(navigated.Task, NavigateMs, ct, "The page took too long to load.");
            bool refused = !(done.IsSuccess && done.HttpStatusCode < 400);
            if (refused && done.HttpStatusCode != 403 && done.HttpStatusCode != 429 && done.HttpStatusCode != 503 && done.HttpStatusCode != 0)
                throw new SourceException("The site answered " + done.HttpStatusCode.ToString(CultureInfo.InvariantCulture) + ".");
            bool check = await IsChallengeAsync();
            if (!refused && !check) return;

            // a site's own script check usually clears by itself in a moment: give it that before bothering the user
            if (check)
            {
                var quiet = DateTime.UtcNow.AddMilliseconds(SilentChallengeMs);
                while (DateTime.UtcNow < quiet)
                {
                    await Task.Delay(ReadPollMs, ct);
                    if (!await IsChallengeAsync()) return;
                }
            }
            Notice?.Invoke("The site wants a check passed. Do it in the window that opened.");
            ShowHost();
            try
            {
                var end = DateTime.UtcNow.AddMilliseconds(ChallengeMs);
                while (DateTime.UtcNow < end)
                {
                    if (check)
                    {
                        await Task.Delay(500, ct);
                        if (!await IsChallengeAsync()) return;
                    }
                    else
                    {
                        navigated = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>();
                        var next = await WaitAsync(navigated.Task, ChallengeMs, ct, "The check wasn't passed in time.");
                        if (next.IsSuccess && next.HttpStatusCode > 0 && next.HttpStatusCode < 400) return;
                    }
                }
                throw new SourceException("The check wasn't passed in time.");
            }
            finally { HideHost(); }
        }

        // a page that is mid-navigation can't be asked: that counts as still checking
        async Task<bool> IsChallengeAsync()
        {
            try { return await view.CoreWebView2.ExecuteScriptAsync(ChallengeScript) == "true"; }
            catch { return true; }
        }

        static async Task<T> WaitAsync<T>(Task<T> task, int ms, CancellationToken ct, string timeoutMessage)
        {
            var delay = Task.Delay(ms, ct);
            var first = await Task.WhenAny(task, delay);
            ct.ThrowIfCancellationRequested();
            if (first != task) throw new SourceException(timeoutMessage);
            return await task;
        }

        // shown without taking focus from Blend's own window
        sealed class HostForm : Form { protected override bool ShowWithoutActivation => true; }

        static Rectangle ParkedBounds() => new Rectangle(OffScreen, OffScreen, HostW, HostH);

        // brings the browser on-screen (centred, shrunk to fit a small screen) so the user can pass a check
        void ShowHost()
        {
            if (host == null || host.IsDisposed) return;
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(HostW, wa.Width), h = Math.Min(HostH, wa.Height);
            host.Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            host.Activate();
        }

        void HideHost() { if (host != null && !host.IsDisposed) host.Bounds = ParkedBounds(); }

        // Every script Blend runs is one synchronous expression that returns text. ExecuteScriptAsync hands back that text JSON-encoded
        // once, so it is decoded once. Anything that is not text (an undefined result, or a Promise, which would arrive as {}) is null.
        async Task<string> RunAsync(string script)
        {
            string raw = await view.CoreWebView2.ExecuteScriptAsync(script);
            return MiniJson.Parse(raw) as string;
        }

        // the page is dropped after every use. Wait for that navigation to finish, or its late "completed" would be taken for the next page's.
        async Task Unload()
        {
            try
            {
                if (view?.CoreWebView2 == null) return;
                navigated = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>();
                view.CoreWebView2.Navigate("about:blank");
                await Task.WhenAny(navigated.Task, Task.Delay(3000));
            }
            catch { }
        }

        public async Task<string> GetTextAsync(string url, SourceDef source, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                current = source;
                await NavigateAsync(url, ct);
                return await RunAsync("document.body ? document.body.innerText : ''") ?? "";
            }
            finally { current = null; await Unload(); gate.Release(); }
        }

        public async Task<PageRows> ReadRowsAsync(string url, SourceDef source, string itemSelector, IDictionary<string, string> fields,
            IDictionary<string, string> pageFields, string nextPageSelector, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                current = source;
                await NavigateAsync(url, ct);
                string args = "{\"item\":" + Q(itemSelector) + ",\"fields\":" + Obj(fields) + ",\"page\":" + Obj(pageFields) + ",\"next\":" + Q(nextPageSelector) + "}";
                string script = ReadScript + "(" + args + ")";
                var result = new PageRows();
                var end = DateTime.UtcNow.AddMilliseconds(ReadWaitMs);
                while (true)
                {
                    // a page that fills itself in with script: look again every 250 ms, up to 5 s, until the items are there
                    string text = await RunAsync(script);
                    var o = (text != null ? MiniJson.Parse(text) : null) as Dictionary<string, object>;
                    result = new PageRows { Next = MiniJson.Str(o, "next") };
                    foreach (var r in MiniJson.Arr(o, "rows") ?? new List<object>())
                        if (r is Dictionary<string, object> row)
                            result.Rows.Add(row.ToDictionary(kv => kv.Key, kv => kv.Value as string ?? "", StringComparer.OrdinalIgnoreCase));
                    foreach (var kv in MiniJson.Obj(o, "page") ?? new Dictionary<string, object>()) result.Page[kv.Key] = kv.Value as string ?? "";
                    int matches = (int)MiniJson.Num(o, "count");
                    result.Diagnostic = o == null
                        ? "the page did not answer the reading script"
                        : "url=" + MiniJson.Str(o, "url") + " | title=" + MiniJson.Str(o, "title") + " | matches=" + matches.ToString(CultureInfo.InvariantCulture)
                          + (string.IsNullOrEmpty(MiniJson.Str(o, "err")) ? "" : " | error=" + MiniJson.Str(o, "err"))
                          + (matches == 0 ? SourceClient.PagePreview(MiniJson.Str(o, "text")) : "");
                    if (matches > 0 || DateTime.UtcNow >= end) break;
                    await Task.Delay(ReadPollMs, ct);
                }
                return result;
            }
            finally { current = null; await Unload(); gate.Release(); }
        }

        public async Task<SourceStream> SniffAsync(string url, SourceDef source, IList<string> steps, IList<string> patterns, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                current = source;
                sniffPatterns = patterns ?? new string[0];
                sniffing = new TaskCompletionSource<SourceStream>();
                await NavigateAsync(url, ct);
                foreach (var step in steps ?? new string[0])
                {
                    if (sniffing.Task.IsCompleted) break;
                    var wait = DateTime.UtcNow.AddSeconds(10);
                    string click = "(function(s){var e=null;try{e=document.querySelector(s);}catch(x){} if(!e)return 'no';e.click();return 'ok';})(" + Q(step) + ")";
                    while (DateTime.UtcNow < wait && await RunAsync(click) != "ok") await Task.Delay(400, ct);
                    await Task.Delay(800, ct);
                }
                // wait for the request to be seen; failing that, ask the page what its video is playing
                var give = DateTime.UtcNow.AddMilliseconds(StreamWaitMs);
                while (!sniffing.Task.IsCompleted && DateTime.UtcNow < give)
                {
                    await Task.Delay(500, ct);
                    string playing = sniffing.Task.IsCompleted ? "" : await RunAsync(VideoScript);
                    if (!string.IsNullOrEmpty(playing) && sniffPatterns.Any(p => playing.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
                        TryCapture(playing, new KeyValuePair<string, string>[] { new KeyValuePair<string, string>("Referer", view.CoreWebView2.Source) });
                }
                var stream = await WaitAsync(sniffing.Task, 1, ct, "No video came up on that page.");
                var cookies = await view.CoreWebView2.CookieManager.GetCookiesAsync(stream.Url);
                if (cookies.Count > 0) stream.Headers["Cookie"] = string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
                return stream;
            }
            finally { sniffing = null; sniffPatterns = new string[0]; current = null; await Unload(); gate.Release(); }
        }

        static string Q(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20 || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        static string Obj(IDictionary<string, string> d) =>
            d == null ? "{}" : "{" + string.Join(",", d.Select(kv => Q(kv.Key) + ":" + Q(kv.Value))) + "}";

        void TearDown()
        {
            try { view?.Dispose(); } catch { }
            try { host?.Dispose(); } catch { }
            view = null; host = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            sniffing?.TrySetCanceled();
            TearDown();
            gate.Dispose();
        }
    }
}
