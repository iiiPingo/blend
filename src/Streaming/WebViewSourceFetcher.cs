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
        const int ScriptMs = 15000, StartMs = 45000;                                 // a script or the browser's start that has not answered by then is stuck
        const int HostW = 1280, HostH = 800, OffScreen = -20000;
        const int CheckW = 560, CheckH = 720;                                        // the compact window a check is passed in                     // the browser window's size, and where it waits while hidden

        // Does the page show a bot or script check (or the redirect after one) right now? (Looked at only; Blend never answers one.) A plain synchronous expression.
        internal const string ChallengeScript = "(function(){try{return /^\\s*(just a moment|redirecting|checking your browser)/i.test(document.title||'')||!!document.querySelector('#challenge-running,#cf-wrapper,#ddg-challenge,iframe[src*=\"challenges.cloudflare.com\"]');}catch(e){return false;}})()";

        // the script that reads a page. Selectors arrive as JSON data in "a"; nothing from a source is ever run as code.
        const string ReadScript = @"(function(a){
  function abs(u){ try { return new URL(u, document.baseURI).href; } catch(e) { return ''; } }
  // several selectors, a, b@src, tried in order (commas inside brackets, parentheses or quotes belong to a selector)
  function parts(spec){
    var out = [], cur = '', depth = 0, q = '';
    for (var i = 0; i < spec.length; i++) {
      var c = spec.charAt(i);
      if (q) { cur += c; if (c === q && spec.charAt(i - 1) !== '\\') q = ''; continue; }
      if (c === '""' || c === ""'"") { q = c; cur += c; continue; }
      if (c === '(' || c === '[') depth++; else if (c === ')' || c === ']') depth--;
      if (c === ',' && depth <= 0) { out.push(cur); cur = ''; continue; }
      cur += c;
    }
    out.push(cur);
    return out.map(function(x){ return x.trim(); }).filter(function(x){ return x; });
  }
  function pick(root, spec){
    if (!spec) return '';
    var ps = parts(spec);
    for (var i = 0; i < ps.length; i++) { var v = one(root, ps[i]); if (v) return v; }
    return '';
  }
  function one(root, spec){
    var at = spec.lastIndexOf('@'), sel = spec, attr = '';
    if (at > 0 && /^[A-Za-z_:][-A-Za-z0-9_:.]*$/.test(spec.slice(at + 1))) { sel = spec.slice(0, at); attr = spec.slice(at + 1); }
    var el = null;
    try { el = root.matches && root.matches(sel) ? root : root.querySelector(sel); } catch(e) {}
    if (!el) return '';
    var v = attr ? (el.getAttribute(attr) || '') : (el.textContent || '');
    if (attr === 'href' || attr === 'src' || attr === 'data-src' || attr === 'data-original' || attr === 'poster') v = abs(v);
    return v.trim();
  }
  var out = { rows: [], next: '', page: {}, count: 0, ready: 0, missing: '', title: '', url: '', err: '', text: '' };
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
      var miss = [];
      for (var n = 0; n < (a.need || []).length; n++) if (!r[a.need[n]]) miss.push(a.need[n]);
      if (!miss.length) out.ready++; else if (!out.missing) out.missing = miss.join(' and ');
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
        SniffChoice choice;                                         // playlists before a pre-roll .mp4, while a page is being sniffed
        List<SourceSubtitle> subs = new List<SourceSubtitle>();     // .vtt / .srt files seen while a page is being sniffed
        string lastFrameUrl;                                        // the newest embed frame the page loaded: the Referer when a request carries none
        const int ManualAfterMs = 7000, ManualExtraMs = 90000;     // when the window is shown for the user on a watch page with no stream yet, and the time it is given
        const int SubtitleWaitMs = 4000, MaxSubs = 16;              // how long to look for dialogue subtitles once the video is found (it stops as soon as a verified one is), and how many to keep
        IList<string> apiParts;                                     // while an episode list's JSON is wanted: what the page's own request for it has in its address
        List<string> apiSeen;                                       // the answers the page itself got
        const int ApiSeenWaitMs = 2000, ApiFetchMs = 20000, MaxApiPages = 12;
        readonly HashSet<string> rejectedSubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // files whose content showed they are thumbnails or not subtitles at all
        readonly List<CoreWebView2Frame> frames = new List<CoreWebView2Frame>();     // the page's child frames: a script is run in each, cross-origin ones too
        bool disposed;
        volatile bool broken;                                       // the browser stopped answering or crashed: the next page starts a new one

        public Action<string> Notice { get; set; }                  // a short message for the user ("pass the check in the window")
        public string DohMode { get; set; }                         // "secure" or "automatic" (see Doh.WebViewMode); empty leaves the profile alone
        public string DohTemplates { get; set; }
        // Whatever the last page left behind (a half-finished check for the stream, a navigation still waiting) is dropped, and a browser
        // that stopped answering is thrown away, so one stuck page can't lock every later one out. Runs first in every page, under the gate.
        void BeginPage()
        {
            sniffing = null; choice = null; subs = new List<SourceSubtitle>(); rejectedSubs.Clear(); lastFrameUrl = null; navigated = null; sniffPatterns = new string[0]; current = null;
            if (broken) { Log.Note("Sources: starting the browser again after it stopped answering"); TearDown(); broken = false; }
        }

        void Leave() { try { gate.Release(); } catch (ObjectDisposedException) { } }

        // an answer that never comes (a hung page, a crashed renderer) becomes an error the user sees, instead of waiting forever
        async Task<T> Bounded<T>(Task<T> task, int ms, CancellationToken ct, string what)
        {
            var first = await Task.WhenAny(task, Task.Delay(ms, ct));
            ct.ThrowIfCancellationRequested();
            if (first != task)
            {
                broken = true;
                throw new SourceException("The browser stopped answering (" + what + "). Try again.");
            }
            return await task;
        }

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
                env = await Bounded(CoreWebView2Environment.CreateAsync(null, Paths.WebView), StartMs, CancellationToken.None, "start");
                await Bounded(view.EnsureCoreWebView2Async(env).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }), StartMs, CancellationToken.None, "start");
            }
            catch (WebView2RuntimeNotFoundException)
            {
                TearDown();
                throw new SourceException("The WebView2 runtime isn't installed, so Sources can't open pages. Install \"Microsoft Edge WebView2 Runtime\" and try again.");
            }
            catch (SourceException) { TearDown(); broken = false; throw; }
            catch (Exception ex)
            {
                TearDown();
                throw new SourceException("Couldn't start the browser for Sources: " + ex.Message);
            }
            var core = view.CoreWebView2;
            core.NewWindowRequested += (o, e) => e.Handled = true;                       // no pop-ups
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationCompleted += (o, e) => navigated?.TrySetResult(e);
            // Every frame and worker, not only the top page: a video player in a cross-origin embed iframe makes its own requests, and
            // the plain two-argument filter shows only the top document's. (An older WebView2 runtime without the overload keeps that.)
            try { core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All); }
            catch { core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All); }
            core.WebResourceRequested += OnRequest;
            core.WebResourceResponseReceived += OnResponse;
            core.IsMuted = true;       // the page plays to sniff, never to be heard
            core.FrameCreated += (o, e) =>
            {
                Track(e.Frame);
            };
            core.FrameNavigationStarting += (o, e) => { if (SourceStore.IsHttp(e.Uri)) lastFrameUrl = e.Uri; };
            core.ProcessFailed += (o, e) =>
            {
                if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
                broken = true;     // the page that was loading will never finish: say so now, and start a new browser for the next one
                Log.Note("Sources: the browser's " + e.ProcessFailedKind + " failed");
                var why = new SourceException("The browser behind Sources crashed. Try again.");
                navigated?.TrySetException(why);
                sniffing?.TrySetException(why);
            };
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
            TryCaptureSubtitle(uri, e.Request.Headers);
        }

        // a video element's own request is not always shown to OnRequest: the finished response is
        void OnResponse(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (current == null) return;
            // the page's own request for its episode list (the JSON the list is built from): kept, whole
            if (apiParts != null && apiSeen != null && apiParts.All(p => e.Request.Uri.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)) _ = ReadApiBodyAsync(e.Response, apiSeen);
            TryCapture(e.Request.Uri, e.Request.Headers);
            // A playlist or an MP4 is also told by what it answers with: an address like /play?id=3 has no .m3u8 or .mp4 in it.
            if (sniffing != null)
            {
                string type = null;
                try { var rh = e.Response?.Headers; if (rh != null && rh.Contains("Content-Type")) type = rh.GetHeader("Content-Type"); } catch { }
                if (SniffChoice.IsStreamContentType(type, out bool playlist)) TryCapture(e.Request.Uri, e.Request.Headers, byType: true, playlist: playlist);
                // a subtitle file by what it answers with, and a stream's JSON answer that lists its tracks
                // (its body is read before it counts: a seek-bar thumbnail file is a .vtt too)
                if ((SourceClient.IsSubtitleContentType(type) || SourceClient.IsSubtitleUrl(e.Request.Uri)) && SourceStore.IsHttp(e.Request.Uri) && !SourceClient.IsThumbnailTrack(e.Request.Uri))
                    _ = ReadSubtitleResponseAsync(e.Response, e.Request.Uri, PickHeaders(e.Request.Headers));
                else if (type != null && type.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0 && subs.Count < MaxSubs)
                    _ = ReadJsonTracksAsync(e.Response, PickHeaders(e.Request.Headers));
            }
        }

        async Task ReadApiBodyAsync(CoreWebView2WebResourceResponseView response, List<string> into)
        {
            try
            {
                string text;
                using (var stream = await response.GetContentAsync())
                {
                    if (stream == null) return;
                    text = Encoding.UTF8.GetString(await ReadUpToAsync(stream, 16 * 1024 * 1024));
                }
                string t = text.TrimStart();
                if (t.StartsWith("{") || t.StartsWith("[")) { if (into.Count < 8) into.Add(text); }
            }
            catch { }
        }

        // a frame, and the frames inside it (the embed that holds the player is often one level down)
        void Track(CoreWebView2Frame frame)
        {
            frames.Add(frame);
            frame.Destroyed += (a, b) => frames.Remove(frame);
            frame.FrameCreated += (a, b) => Track(b.Frame);
        }

        // reads a body up to a size, however many pieces it comes in
        static async Task<byte[]> ReadUpToAsync(System.IO.Stream stream, int max)
        {
            var buffer = new byte[max];
            int total = 0, n;
            while (total < max && (n = await stream.ReadAsync(buffer, total, max - total)) > 0) total += n;
            var bytes = new byte[total];
            Array.Copy(buffer, bytes, total);
            return bytes;
        }

        // Referer, Origin and User-Agent of a request, read by walking the list (asking for a header the request doesn't have throws)
        static Dictionary<string, string> PickHeaders(IEnumerable<KeyValuePair<string, string>> headers)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var h in headers)
                    if (h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                        if (!string.IsNullOrEmpty(h.Value)) d[h.Key] = h.Value;
            }
            catch { }
            return d;
        }

        // A subtitle response: its first 64 KB are read. A web page, an empty answer or a thumbnail storyboard (cues that are pictures) is
        // thrown out for good; anything else is a verified dialogue file, which is what ends the wait for subtitles.
        async Task ReadSubtitleResponseAsync(CoreWebView2WebResourceResponseView response, string uri, Dictionary<string, string> headers)
        {
            var mine = sniffing;      // an answer that comes in after this page is done belongs to no episode
            try
            {
                byte[] bytes;
                using (var stream = await response.GetContentAsync())
                {
                    if (stream == null) { AddSubtitle(uri, headers, verified: false, mine); return; }
                    bytes = await ReadUpToAsync(stream, 64 * 1024);
                }
                if (sniffing != mine) return;
                if (!SubtitleFiles.LooksLikeSubtitle(bytes)) { RejectSubtitle(uri, "empty or a web page"); return; }
                if (SourceClient.IsThumbnailVtt(Encoding.UTF8.GetString(bytes))) { RejectSubtitle(uri, "a seek-bar thumbnail file"); return; }
                AddSubtitle(uri, headers, verified: true, mine);
            }
            catch { AddSubtitle(uri, headers, verified: false, mine); }      // unreadable now: kept as a candidate, checked when it is downloaded
        }

        void RejectSubtitle(string uri, string why)
        {
            if (!rejectedSubs.Add(uri)) return;
            subs.RemoveAll(x => string.Equals(x.Url, uri, StringComparison.OrdinalIgnoreCase));
            Log.Note("Sources: left out " + uri + " (" + why + ")");
        }

        void AddSubtitle(string uri, Dictionary<string, string> headers, bool verified, TaskCompletionSource<SourceStream> forPage)
        {
            if (sniffing == null || sniffing != forPage || rejectedSubs.Contains(uri)) return;
            var have = subs.FirstOrDefault(x => string.Equals(x.Url, uri, StringComparison.OrdinalIgnoreCase));
            if (have != null) { if (verified) have.Verified = true; foreach (var kv in headers) if (!have.Headers.ContainsKey(kv.Key)) have.Headers[kv.Key] = kv.Value; return; }
            if (subs.Count >= MaxSubs) return;
            var sub = new SourceSubtitle { Url = uri, Verified = verified };
            foreach (var kv in headers) sub.Headers[kv.Key] = kv.Value;
            subs.Add(sub);
        }

        async Task ReadJsonTracksAsync(CoreWebView2WebResourceResponseView response, Dictionary<string, string> headers)
        {
            var mine = sniffing;
            try
            {
                string text;
                using (var stream = await response.GetContentAsync())
                {
                    if (stream == null) return;
                    text = Encoding.UTF8.GetString(await ReadUpToAsync(stream, 256 * 1024));     // the first 256 KB: a stream's answer is small, and a bigger one is not that
                }
                if (text.IndexOf("track", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("subtitle", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("caption", StringComparison.OrdinalIgnoreCase) < 0) return;
                foreach (var t in SourceClient.ParseSubtitleJson(text))
                {
                    if (sniffing == null || sniffing != mine || subs.Count >= MaxSubs || rejectedSubs.Contains(t.Url)) continue;
                    var have = subs.FirstOrDefault(x => x.Url == t.Url);
                    if (have != null) { have.Verified = true; if (string.IsNullOrEmpty(have.Label)) have.Label = t.Label; if (string.IsNullOrEmpty(have.Lang)) have.Lang = t.Lang; continue; }
                    foreach (var kv in headers) t.Headers[kv.Key] = kv.Value;
                    subs.Add(t);
                }
            }
            catch { }
        }

        // a .vtt or .srt a page's player asks for (from any frame) while the video is being found: kept with the headers of that request.
        // It is never taken for the video itself, and thumbnail strips (sprite, thumb, preview, storyboard) are left out.
        void TryCaptureSubtitle(string uri, IEnumerable<KeyValuePair<string, string>> headers, bool byType = false)
        {
            if (sniffing == null || subs.Count >= MaxSubs || !SourceStore.IsHttp(uri) || SourceClient.IsThumbnailTrack(uri) || rejectedSubs.Contains(uri) || !byType && !SourceClient.IsSubtitleUrl(uri) || subs.Any(x => x.Url == uri)) return;
            // a candidate from the request alone: its body has not been seen, so it does not end the wait (the response confirms or removes it)
            var sub = new SourceSubtitle { Url = uri };
            foreach (var kv in PickHeaders(headers)) sub.Headers[kv.Key] = kv.Value;
            subs.Add(sub);
        }

        void TryCapture(string uri, IEnumerable<KeyValuePair<string, string>> headers, bool byType = false, bool playlist = false)
        {
            var sn = sniffing;
            var ch = choice;
            if (sn == null || ch == null || sn.Task.IsCompleted || !byType && !sniffPatterns.Any(p => uri.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)) return;
            if (SourceClient.IsAdOrPreviewUrl(uri)) return;      // a preview strip, an ad or a tracker is not the episode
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
            // the Referer is the one of this request (the embed frame's own address); with none, the newest embed frame's address
            if (!s.Headers.ContainsKey("Referer") && lastFrameUrl != null) s.Headers["Referer"] = lastFrameUrl;
            // an embed's request often has a Referer and no Origin: its site is the Origin (the Referer itself is never replaced)
            if (!s.Headers.ContainsKey("Origin") && s.Headers.TryGetValue("Referer", out var rf) && SourceClient.OriginOf(rf) is string origin) s.Headers["Origin"] = origin;
            var pick = ch.Offer(s, DateTime.UtcNow, playlist);
            if (pick != null) sn.TrySetResult(pick);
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
            bool check = await IsChallengeAsync(ct);
            if (!refused && !check) return;

            // a site's own script check usually clears by itself in a moment: give it that before bothering the user
            if (check)
            {
                var quiet = DateTime.UtcNow.AddMilliseconds(SilentChallengeMs);
                while (DateTime.UtcNow < quiet)
                {
                    await Task.Delay(ReadPollMs, ct);
                    if (!await IsChallengeAsync(ct)) return;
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
                        if (!await IsChallengeAsync(ct)) return;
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
        async Task<bool> IsChallengeAsync(CancellationToken ct)
        {
            try { return await Bounded(view.CoreWebView2.ExecuteScriptAsync(ChallengeScript), ScriptMs, ct, "reading the page") == "true"; }
            catch (SourceException) { throw; }
            catch (OperationCanceledException) { throw; }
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
            int w = Math.Min(CheckW, wa.Width), h = Math.Min(CheckH, wa.Height);     // a check's box is small: a compact window, above the player
            host.TopMost = true;
            host.Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            host.BringToFront();        // moving a window doesn't raise it: it could come up behind the player
            host.Activate();
        }

        void HideHost() { if (host != null && !host.IsDisposed) { host.TopMost = false; host.Bounds = ParkedBounds(); } }

        // Every script Blend runs is one synchronous expression that returns text. ExecuteScriptAsync hands back that text JSON-encoded
        // once, so it is decoded once. Anything that is not text (an undefined result, or a Promise, which would arrive as {}) is null.
        async Task<string> RunAsync(string script, CancellationToken ct)
        {
            string raw = await Bounded(view.CoreWebView2.ExecuteScriptAsync(script), ScriptMs, ct, "reading the page");
            return MiniJson.Parse(raw) as string;
        }

        // the page is dropped after every use. Wait for that navigation to finish, or its late "completed" would be taken for the next page's.
        async Task Unload()
        {
            try
            {
                if (broken || view?.CoreWebView2 == null) return;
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
                BeginPage();
                current = source;
                await NavigateAsync(url, ct);
                return await RunAsync("document.body ? document.body.innerText : ''", ct) ?? "";
            }
            finally { current = null; await Unload(); Leave(); }
        }

        public async Task<PageRows> ReadRowsAsync(string url, SourceDef source, string itemSelector, IDictionary<string, string> fields,
            IDictionary<string, string> pageFields, string nextPageSelector, IList<string> need, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                BeginPage();
                current = source;
                await NavigateAsync(url, ct);
                string args = "{\"item\":" + Q(itemSelector) + ",\"fields\":" + Obj(fields) + ",\"page\":" + Obj(pageFields) + ",\"next\":" + Q(nextPageSelector) + ",\"need\":[" + string.Join(",", (need ?? new string[0]).Select(Q)) + "]}";
                string script = ReadScript + "(" + args + ")";
                var result = new PageRows();
                var end = DateTime.UtcNow.AddMilliseconds(ReadWaitMs);
                while (true)
                {
                    // a page that fills itself in with script: look again every 250 ms, up to 5 s, until the items are there
                    string text = await RunAsync(script, ct);
                    var o = (text != null ? MiniJson.Parse(text) : null) as Dictionary<string, object>;
                    result = new PageRows { Next = MiniJson.Str(o, "next") };
                    foreach (var r in MiniJson.Arr(o, "rows") ?? new List<object>())
                        if (r is Dictionary<string, object> row)
                            result.Rows.Add(row.ToDictionary(kv => kv.Key, kv => kv.Value as string ?? "", StringComparer.OrdinalIgnoreCase));
                    foreach (var kv in MiniJson.Obj(o, "page") ?? new Dictionary<string, object>()) result.Page[kv.Key] = kv.Value as string ?? "";
                    int matches = (int)MiniJson.Num(o, "count"), ready = (int)MiniJson.Num(o, "ready");
                    bool last = DateTime.UtcNow >= end;
                    result.Diagnostic = o == null
                        ? "the page did not answer the reading script"
                        : "url=" + MiniJson.Str(o, "url") + " | title=" + MiniJson.Str(o, "title") + " | matches=" + matches.ToString(CultureInfo.InvariantCulture)
                          + (string.IsNullOrEmpty(MiniJson.Str(o, "err")) ? "" : " | error=" + MiniJson.Str(o, "err"))
                          + (matches == 0 ? SourceClient.PagePreview(MiniJson.Str(o, "text")) : "");
                    // done when some item has all it needs (a title and a link); a page that is still filling its cards in is looked at again
                    if (matches > 0 && ready == 0 && last)
                    {
                        result.Diagnostic += " | discarded: " + matches.ToString(CultureInfo.InvariantCulture) + " items matched but none has a " + (MiniJson.Str(o, "missing") ?? "title and link") + " after " + (ReadWaitMs / 1000).ToString(CultureInfo.InvariantCulture) + " s";
                        Log.Note("Sources: " + result.Diagnostic);
                    }
                    if (ready > 0 || last) break;
                    await Task.Delay(ReadPollMs, ct);
                }
                return result;
            }
            finally { current = null; await Unload(); Leave(); }
        }

        public async Task<SourceStream> SniffAsync(string url, SourceDef source, IList<string> steps, IList<string> patterns, CancellationToken ct)
        {
            bool shownCheck = false, shownManual = false;
            await gate.WaitAsync(ct);
            try
            {
                BeginPage();
                // a page left over from the last episode (a cancelled one, a check that timed out) is unloaded before this one starts
                string left = view?.CoreWebView2?.Source;
                if (!string.IsNullOrEmpty(left) && left != "about:blank") await Unload();
                current = source;
                sniffPatterns = patterns ?? new string[0];
                sniffing = new TaskCompletionSource<SourceStream>();
                choice = new SniffChoice(sniffPatterns);
                bool watch = IsWatchPage(url);
                await NavigateAsync(url, ct);
                var navDone = DateTime.UtcNow;
                if (watch) _ = ClickToStartAsync(sniffing, choice, ct);
                foreach (var step in steps ?? new string[0])
                {
                    if (sniffing.Task.IsCompleted) break;
                    var wait = DateTime.UtcNow.AddSeconds(10);
                    string click = "(function(s){var e=null;try{e=document.querySelector(s);}catch(x){} if(!e)return 'no';e.click();return 'ok';})(" + Q(step) + ")";
                    while (DateTime.UtcNow < wait && await RunAsync(click, ct) != "ok") await Task.Delay(400, ct);
                    await Task.Delay(800, ct);
                }
                // wait for the request to be seen; failing that, ask the page what its video is playing
                var give = DateTime.UtcNow.AddMilliseconds(StreamWaitMs);
                DateTime? checkSince = null;
                while (!sniffing.Task.IsCompleted && DateTime.UtcNow < give)
                {
                    await Task.Delay(500, ct);
                    // 8 s on a watch page and still no stream: the window is shown, so the user can click a server or the play button
                    if (watch && !shownManual && !sniffing.Task.IsCompleted && (DateTime.UtcNow - navDone).TotalMilliseconds >= ManualAfterMs)
                    {
                        shownManual = true;
                        Notice?.Invoke("No video yet. Click a server or the play button in the window that opened.");
                        Log.Note("Sources: no stream " + (ManualAfterMs / 1000) + " s after the watch page loaded; the window was shown");
                        ShowHost();
                        var more = DateTime.UtcNow.AddMilliseconds(ManualExtraMs);
                        if (more > give) give = more;
                    }
                    // A check that comes up while the page is being watched (not only on load) is shown to the user, once, in the compact
                    // window, and the wait does not run out while they pass it. The window goes away when the stream is found (below).
                    if (!sniffing.Task.IsCompleted && await IsChallengeAsync(ct))
                    {
                        var now = DateTime.UtcNow;
                        if (checkSince == null) checkSince = now;
                        if (!shownCheck && (now - checkSince.Value).TotalMilliseconds >= SilentChallengeMs)
                        {
                            shownCheck = true;
                            Notice?.Invoke("The site wants a check passed. Do it in the window that opened.");
                            Log.Note("Sources: a Cloudflare check came up on an episode page; the window was shown");
                            ShowHost();
                        }
                        if ((now - checkSince.Value).TotalMilliseconds < ChallengeMs) give = now.AddMilliseconds(5000) > give ? now.AddMilliseconds(5000) : give;
                    }
                    else checkSince = null;
                    var due = choice.Due(DateTime.UtcNow);     // only a non-playlist was seen, and no playlist followed: use it
                    if (due != null) sniffing.TrySetResult(due);
                    string playing = sniffing.Task.IsCompleted ? "" : await RunAsync(VideoScript, ct);
                    if (!string.IsNullOrEmpty(playing) && sniffPatterns.Any(p => playing.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
                        TryCapture(playing, new KeyValuePair<string, string>[] { new KeyValuePair<string, string>("Referer", view.CoreWebView2.Source) });
                }
                if (!sniffing.Task.IsCompleted && choice.Held != null) sniffing.TrySetResult(choice.Held);     // the wait is over: a held .mp4 beats nothing
                var stream = await WaitAsync(sniffing.Task, 1, ct, "No video came up on that page.");
                // An embed player asks for its subtitles right after its playlist: the page stays open a little longer (unless a subtitle
                // request already came), and the page's own <track> elements are read before it is unloaded.
                await CollectSubtitlesAsync(ct);
                // a blob: track that was never read out has nothing to give mpv
                stream.Subtitles = subs.Where(x => !x.IsBlob || x.Verified && x.Content != null).ToList();
                if (IsWatchPage(url))
                    Log.Note("Sources: Captured " + stream.Subtitles.Count.ToString(CultureInfo.InvariantCulture) + " subtitle track(s)" +
                        (stream.Subtitles.Count > 0 ? ": " + string.Join(" ", stream.Subtitles.Select(x => x.Url)) : ""));
                try   // the video's address is found: a slow cookie jar costs the cookies, not the video
                {
                    var cookies = await Bounded(view.CoreWebView2.CookieManager.GetCookiesAsync(stream.Url), 5000, ct, "reading cookies");
                    if (cookies.Count > 0) stream.Headers["Cookie"] = string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
                }
                catch (SourceException) { }
                return stream;
            }
            finally { if (shownCheck || shownManual) HideHost(); sniffing = null; choice = null; sniffPatterns = new string[0]; current = null; await Unload(); Leave(); }
        }

        // A click-to-load embed player starts nothing until someone clicks it. On a watch page that has not asked for a playlist 3 s
        // after loading, a real mouse click (the browser's own input, which also reaches inside a cross-origin iframe) goes to the
        // middle of the biggest frame or video, once.
        internal const int ClickAfterMs = 3000;
        internal static bool IsWatchPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath.IndexOf("/watch/", StringComparison.OrdinalIgnoreCase) >= 0;

        // the middle of the largest iframe or video (else of an element that looks like the player), scrolled into view: "x,y" in page pixels, or ""
        internal const string PlayerCenterScript = "(function(){try{var best=null,area=0,els=document.querySelectorAll('iframe,video');for(var i=0;i<els.length;i++){var r=els[i].getBoundingClientRect(),a=r.width*r.height;if(a>area){area=a;best=els[i];}}if(!best){var c=document.querySelector('#player,.player,[id*=player],[class*=player]');if(c){var r2=c.getBoundingClientRect();best=c;area=r2.width*r2.height;}}if(!best||area<2500)return '';best.scrollIntoView({block:'center',inline:'center'});var q=best.getBoundingClientRect();var x=Math.max(1,Math.min(innerWidth-1,Math.round(q.left+q.width/2))),y=Math.max(1,Math.min(innerHeight-1,Math.round(q.top+q.height/2)));return x+','+y;}catch(e){return '';}})()";

        async Task ClickToStartAsync(TaskCompletionSource<SourceStream> mine, SniffChoice ch, CancellationToken ct)
        {
            try
            {
                await Task.Delay(ClickAfterMs, ct);
                if (sniffing != mine || mine.Task.IsCompleted || ch.SeenPlaylist || view?.CoreWebView2 == null) return;
                string at = await RunAsync(PlayerCenterScript, ct);
                var xy = (at ?? "").Split(',');
                if (xy.Length != 2 || !int.TryParse(xy[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) || !int.TryParse(xy[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) return;
                string pos = "\"x\":" + x.ToString(CultureInfo.InvariantCulture) + ",\"y\":" + y.ToString(CultureInfo.InvariantCulture);
                var core = view.CoreWebView2;
                await Bounded(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseMoved\"," + pos + "}"), ScriptMs, ct, "clicking the player");
                await Bounded(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\"," + pos + ",\"button\":\"left\",\"clickCount\":1}"), ScriptMs, ct, "clicking the player");
                await Bounded(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\"," + pos + ",\"button\":\"left\",\"clickCount\":1}"), ScriptMs, ct, "clicking the player");
                ch.Extend(DateTime.UtcNow);     // what the click starts gets the whole wait
                Log.Note("Sources: no playlist " + (ClickAfterMs / 1000) + " s after the page loaded, so the player area was clicked at " + at);
            }
            catch (Exception ex) { if (!(ex is OperationCanceledException)) Log.Note("Sources: the click on the player failed: " + ex.Message); }
        }

        // The subtitle and caption tracks of a document, in one synchronous pass (it is run on the page and in every frame, every 300 ms):
        //  - every <track> of captions or subtitles (thumbnails, metadata and chapters left out), through the light DOM and shadow roots;
        //  - a blob: track (Vidstack mounts the active one that way) is read inside its own frame with fetch() the first time it is seen,
        //    kept in window.__blendBlobSubs, and its text is returned from the next pass on (content is null until it has arrived);
        //  - Vidstack's <media-player>.textTracks, for tracks with an http(s) address whose <track> element has no src;
        //  - captions are turned on so a lazy player makes its requests: Vidstack's and Plyr's caption buttons are pressed when
        //    aria-pressed is false (a few times at most), and the first English text track is set to showing.
        // Each track comes back as { kind, label, lang (srclang), src, content, page } with the document's own address as page (the Referer).
        internal const string TrackScript = @"(function(){var out=[];
var cache=window.__blendBlobSubs=window.__blendBlobSubs||{};
function abs(u,doc){try{return new URL(u,doc.baseURI).href;}catch(e){return '';}}
function deep(root,sel,acc,depth){
  try{[].forEach.call(root.querySelectorAll(sel),function(e){if(acc.indexOf(e)<0)acc.push(e);});}catch(e){}
  if(depth>6)return acc;
  var all=[];try{all=root.querySelectorAll('*');}catch(e){}
  for(var i=0;i<all.length&&i<6000;i++){var sr=all[i].shadowRoot;if(sr)deep(sr,sel,acc,depth+1);}
  return acc;
}
function blobText(src){
  var c=cache[src];
  if(!c){cache[src]={pending:true};
    try{fetch(src).then(function(r){return r.text();}).then(function(t){cache[src]={done:true,text:t};}).catch(function(){cache[src]={done:true,text:''};});}
    catch(e){cache[src]={done:true,text:''};}
    return null;}
  return c.done?c.text:null;
}
function scan(doc){try{
  var page=doc.location?doc.location.href:'';
  var ts=deep(doc,'track[kind=""captions""],track[kind=""subtitles""],video track[src],track[src^=""blob:""]',[],0);
  for(var i=0;i<ts.length;i++){var t=ts[i],k=(t.getAttribute('kind')||'subtitles').toLowerCase();
    if(k==='thumbnails'||k==='metadata'||k==='chapters')continue;
    var s=t.getAttribute('src');if(!s)continue;
    var u=/^blob:/i.test(s)?s:abs(s,doc);if(!u)continue;
    out.push({src:u,label:t.getAttribute('label')||t.label||'',lang:t.getAttribute('srclang')||t.srclang||'',kind:(t.getAttribute('kind')||'').toLowerCase(),content:/^blob:/i.test(u)?blobText(u):null,page:page});}
  var mp=deep(doc,'media-player',[],0)[0];
  if(mp&&mp.textTracks){var arr=[];try{arr=Array.from(mp.textTracks);}catch(e){for(var q=0;q<(mp.textTracks.length||0);q++)arr.push(mp.textTracks[q]);}
    for(var a=0;a<arr.length;a++){var x=arr[a],xs=x&&x.src,xk=((x&&x.kind)||'').toLowerCase();
      if(typeof xs==='string'&&/^https?:/i.test(xs)&&xk!=='thumbnails'&&xk!=='metadata'&&xk!=='chapters')out.push({src:xs,label:x.label||'',lang:x.language||'',kind:xk,content:null,page:page});}}
  var n=window.__blendCaptionClicks||0;
  if(n<6){var cb=deep(doc,'media-caption-button[aria-pressed=""false""],.vds-caption-button[aria-pressed=""false""],.plyr__control[data-plyr=""captions""][aria-pressed=""false""]',[],0);
    if(cb.length){window.__blendCaptionClicks=n+1;try{cb[0].click();}catch(e){}}}
  var vs=deep(doc,'video',[],0);
  for(var j=0;j<vs.length;j++){var tt=vs[j].textTracks;if(!tt)continue;
    for(var r=0;r<tt.length;r++){var y=tt[r];if((y.kind==='subtitles'||y.kind==='captions')&&(/^en/i.test(y.language||'')||/english/i.test(y.label||''))){if(y.mode!=='showing')y.mode='showing';break;}}}
}catch(e){}}
scan(document);
var fr=document.querySelectorAll('iframe');
for(var j=0;j<fr.length;j++){try{if(fr[j].contentDocument)scan(fr[j].contentDocument);}catch(e){}}
return JSON.stringify(out);})()";

        // Once the video is found the page stays open for up to 4 s for its subtitles, and the wait ends as soon as a verified one is captured:
        // by the network (the requests the player makes) or by the tracks in the page and in every frame
        async Task CollectSubtitlesAsync(CancellationToken ct)
        {
            var end = DateTime.UtcNow.AddMilliseconds(SubtitleWaitMs);
            while (true)
            {
                await ScanTracksAsync(ct);
                if (SourceClient.HasDialogue(subs) || DateTime.UtcNow >= end) return;      // a thumbnail file never ends the wait
                await Task.Delay(300, ct);
            }
        }

        async Task ScanTracksAsync(CancellationToken ct)
        {
            try { AddTracksFrom(await RunAsync(TrackScript, ct)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Note("Sources: reading the page's subtitle tracks failed: " + ex.Message); }
            foreach (var frame in frames.ToList())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var read = frame.ExecuteScriptAsync(TrackScript);
                    if (await Task.WhenAny(read, Task.Delay(2000, ct)) != read) continue;
                    AddTracksFrom(MiniJson.Parse(await read) as string);
                }
                catch (OperationCanceledException) { throw; }
                catch { }       // a frame that has just gone
            }
        }

        void AddTracksFrom(string text) => SourceClient.MergeTracks(subs, rejectedSubs, text, MaxSubs);

        public async Task<ApiPages> ReadApiAsync(string pageUrl, SourceDef source, string apiUrl, IList<string> intercept, CancellationToken ct)
        {
            var result = new ApiPages();
            await gate.WaitAsync(ct);
            try
            {
                BeginPage();
                current = source;
                apiParts = intercept != null && intercept.Count > 0 ? intercept : null;
                apiSeen = result.Seen;
                await NavigateAsync(pageUrl, ct);
                // the page's own request for the list is made while it settles: it is given a moment
                var wait = DateTime.UtcNow.AddMilliseconds(ApiSeenWaitMs);
                while (result.Seen.Count == 0 && DateTime.UtcNow < wait) await Task.Delay(100, ct);
                // the whole list, asked for from inside the page (its own site and cookies); the pages after it when the answer names them
                string url = apiUrl, last = null;
                for (int i = 0; i < MaxApiPages && url != null; i++)
                {
                    string body = await FetchTextInPageAsync(url, ct);
                    string t = (body ?? "").TrimStart();
                    if (!(t.StartsWith("{") || t.StartsWith("[")) || body == last) break;
                    result.Fetched.Add(body);
                    last = body;
                    url = SourceClient.NextApiUrl(url, body);
                }
                return result;
            }
            finally { apiParts = null; apiSeen = null; current = null; await Unload(); Leave(); }
        }

        // A GET from inside the page. The answer is not awaited as a Promise: it is stored in the page and read on later calls, which return
        // "P" while it is pending and "D" plus the text when it is in.
        async Task<string> FetchTextInPageAsync(string url, CancellationToken ct, string accept = "application/json")
        {
            string call = "(function(u,a){var k='__blendApi';var m=window[k]=window[k]||{};if(m[u]===undefined){m[u]={pending:true};try{fetch(u,{credentials:'include',headers:{'Accept':a}}).then(function(r){return r.text();}).then(function(t){m[u]={done:true,text:t};}).catch(function(){m[u]={done:true,text:''};});}catch(e){m[u]={done:true,text:''};}return 'P';}var c=m[u];return c.done?'D'+c.text:'P';})(" + Q(url) + "," + Q(accept) + ")";
            var end = DateTime.UtcNow.AddMilliseconds(ApiFetchMs);
            while (DateTime.UtcNow < end)
            {
                string r = await RunAsync(call, ct);
                if (r != null && r.StartsWith("D", StringComparison.Ordinal)) return r.Substring(1);
                await Task.Delay(200, ct);
            }
            return null;
        }

        // the page's inline scripts that carry SvelteKit data with an episodes list (the text of each)
        internal const string SvelteScriptsScript = @"(function(){var re=/__sveltekit_[A-Za-z0-9_]+\s*\.\s*resolve\s*\(/;var out=[];var ss=document.scripts;for(var i=0;i<ss.length;i++){var t=ss[i].textContent||'';if(re.test(t)&&t.indexOf('episodes:')>=0)out.push(t);}return JSON.stringify(out);})()";

        public async Task<List<string>> ReadSvelteAsync(string pageUrl, SourceDef source, string watchUrl, int minimum, CancellationToken ct)
        {
            var results = new List<string>();
            await gate.WaitAsync(ct);
            try
            {
                BeginPage();
                current = source;
                await NavigateAsync(pageUrl, ct);
                int best = 0;
                // a) the page's own scripts (it is given a moment to have them)
                var end = DateTime.UtcNow.AddMilliseconds(2000);
                List<string> scripts;
                while (true)
                {
                    scripts = (MiniJson.Parse(await RunAsync(SvelteScriptsScript, ct) ?? "[]") as List<object> ?? new List<object>()).OfType<string>().ToList();
                    if (scripts.Count > 0 || DateTime.UtcNow >= end) break;
                    await Task.Delay(250, ct);
                }
                foreach (var script in scripts) best = Math.Max(best, await ResolveSvelteAsync(script, results, ct));
                // b) too few there: the player's page, fetched from inside this one (same site, its cookies), is read for the same script
                if (best < minimum && !string.IsNullOrEmpty(watchUrl))
                {
                    string html = await FetchTextInPageAsync(watchUrl, ct, "text/html,application/xhtml+xml");
                    foreach (var script in SourceClient.ExtractSvelteScripts(html)) best = Math.Max(best, await ResolveSvelteAsync(script, results, ct));
                }
                return results;
            }
            finally { current = null; await Unload(); Leave(); }
        }

        // runs one script against the stand-in for the site's resolve (see SourceClient.SvelteWrapper) and keeps what it gave
        async Task<int> ResolveSvelteAsync(string script, List<string> into, CancellationToken ct)
        {
            string wrapper = SourceClient.SvelteWrapper(script);
            if (wrapper == null) return 0;
            string json = await RunAsync(wrapper, ct);
            if (string.IsNullOrEmpty(json)) { Log.Note("Sources: a SvelteKit script gave nothing when run"); return 0; }
            into.Add(json);
            return SourceClient.EpisodeCount(json);
        }

        public async Task<IDictionary<string, string>> BrowserHeadersAsync(string url, CancellationToken ct)
        {
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var core = disposed ? null : view?.CoreWebView2;
                if (core == null) return h;      // no page has been opened yet: the profile has been asked for nothing
                var read = core.CookieManager.GetCookiesAsync(url);
                if (await Task.WhenAny(read, Task.Delay(3000, ct)) != read) return h;
                var cookies = await read;
                if (cookies.Count == 0) return h;
                h["Cookie"] = string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value));
                h["User-Agent"] = core.Settings.UserAgent;      // a check's cookie is tied to the User-Agent that passed it
            }
            catch { }
            return h;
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
            frames.Clear();       // they went with the browser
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
