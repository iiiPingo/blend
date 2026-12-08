using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Episodes from a Sources tab source: every episode is a row in Up next (source://<source>/<show>/<number>), and only the one
    // being played has a video address, found when it is played. A row with no show behind it is never sent to mpv.
    sealed partial class MainForm
    {
        sealed class ActiveSource
        {
            public SourceDef Def;
            public SourceAnime Anime;
            public List<SourceEpisode> Episodes;
        }

        ActiveSource activeSource;
        bool sourceHeadersSet;
        ISourceFetcher sourceFetcher;
        SourceClient sourceClient;
        public Func<ISourceFetcher> SourceFetcherFactory { get; set; }     // tests: a fake browser

        // the browser is created the first time a source needs a page, and closed with the player
        SourceClient SourcesClient => sourceClient ?? (sourceClient = new SourceClient(() =>
            sourceFetcher ?? (sourceFetcher = SourceFetcherFactory != null ? SourceFetcherFactory() : NewBrowserFetcher())));

        ISourceFetcher NewBrowserFetcher()
        {
            Doh.WebViewMode(st, out string mode, out string templates);
            return new WebViewSourceFetcher { Notice = ShowToast, DohMode = mode, DohTemplates = templates };
        }

        const string SourceScheme = "source://";
        static string SourceKey(SourceDef d, SourceAnime a, int index) => SourceScheme + d.Id + "/" + a.Key + "/" + index.ToString(CultureInfo.InvariantCulture);
        static bool IsSourceKey(string p) => p != null && p.StartsWith(SourceScheme, StringComparison.OrdinalIgnoreCase);

        static bool TryParseSourceKey(string key, out string sourceId, out string showKey, out int index)
        {
            sourceId = showKey = null; index = -1;
            if (!IsSourceKey(key)) return false;
            var parts = key.Substring(SourceScheme.Length).Split('/');
            if (parts.Length != 3) return false;
            sourceId = parts[0]; showKey = parts[1];
            return int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
        }

        // "<clean title> - <ep>": what the file-name parser, AniSkip, Discord and the trackers read the episode from
        string SourceDisplayName(SourceAnime a, SourceEpisode ep)
        {
            string title = a.Name(st.AnimeTitle);
            if (title.Length == 0) title = "Episode";
            return ep.Number > 0 ? title + " - " + ep.Number.ToString("00", CultureInfo.InvariantCulture) : title + (string.IsNullOrEmpty(ep.Title) ? "" : " - " + ep.Title);
        }

        public Task PlaySourceAsync(SourcePlay pick) => pick == null ? Task.CompletedTask : PlaySourceAsync(pick.Def, pick.Anime, pick.Episodes, pick.Index, true);

        // rebuild: a show picked from the Sources tab (its whole episode list becomes Up next); else just another row of the show already playing
        async Task PlaySourceAsync(SourceDef def, SourceAnime anime, List<SourceEpisode> eps, int index, bool rebuild)
        {
            if (closing || player == null || def == null || anime == null || eps == null || index < 0 || index >= eps.Count) return;
            if (!st.Streaming) { ShowToast("Enable torrent streaming in Settings > Streaming first"); return; }
            var owner = activeSource;
            CancelAndDispose(ref streamCts);
            var cts = new CancellationTokenSource();
            streamCts = cts;
            ShowStreamStatus("Finding the video...");
            SourceStream stream;
            try { stream = await SourcesClient.ResolveAsync(def, eps[index], cts.Token); }
            catch (OperationCanceledException) { HideStreamStatus(); return; }
            catch (Exception ex)
            {
                HideStreamStatus();
                if (!closing) ShowToast(ex is SourceException ? ex.Message : "Couldn't open that episode");
                return;
            }
            if (cts.IsCancellationRequested || closing) return;
            HideStreamStatus();
            if (!rebuild && !ReferenceEquals(activeSource, owner)) return;     // the stream was closed or replaced while the page loaded

            SaveResumeProgress();
            if (rebuild)
            {
                ResetStreamState(dropTorrent: true);
                activeSource = new ActiveSource { Def = def, Anime = anime, Episodes = eps };
            }
            string key = SourceKey(def, anime, index);
            IsStream = true;
            CurrentDisplayName = SourceDisplayName(anime, eps[index]);
            CurrentStreamHash = "src-" + def.Id + "-" + anime.Key;       // resume and watched ticks per episode
            CurrentStreamFileId = index + 1;
            streamQueuePath = key;
            if (rebuild)
                queue.SyncStream(key, eps.Select((e, i) => (SourceKey(def, anime, i), SourceDisplayName(anime, e), i + 1, i.ToString("D5", CultureInfo.InvariantCulture))).ToList());
            aniSkip.StreamMalHint = anime.MalId;
            ApplyMpvStreamOptions(true);
            ApplySourceHeaders(stream);
            await ApplyDnsRelayIfNeededAsync(stream.Url);
            if (closing || !IsStream || streamQueuePath != key) return;         // closed or replaced while the name was being checked
            OpenInternal(stream.Url, isStreamLoad: true);
        }

        // mpv uses Windows' DNS. When Windows can't find the video's host and encrypted DNS is on, mpv fetches through the local
        // DoH proxy instead (it carries https too), so playback works without changing Windows DNS settings.
        public Func<string, Task<bool>> DnsFailsForTest { get; set; }

        async Task ApplyDnsRelayIfNeededAsync(string url)
        {
            string proxy = Doh.ProxyUrl;
            if (player == null || proxy == null && DnsFailsForTest == null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
            bool fails = DnsFailsForTest != null ? await DnsFailsForTest(u.Host) : await Doh.SystemDnsFailsAsync(u.Host);
            if (!fails || closing) return;
            proxy = proxy ?? "http://127.0.0.1:1";                // (tests have no proxy running)
            player.Set("stream-lavf-o", "http_proxy=" + proxy);
            player.Set("demuxer-lavf-o", "http_proxy=" + proxy);   // HLS fetches its segments through the demuxer's own options
            sourceHeadersSet = true;                               // cleared together with the headers
            Log.Note("DoH relay for a stream whose host Windows DNS can't find");
        }

        // a row of Up next that belongs to the show playing
        async Task OpenSourceRowAsync(QueueItem item)
        {
            var a = activeSource;
            if (!TryParseSourceKey(item.Path, out string id, out string showKey, out int index) || a == null ||
                a.Def.Id != id || a.Anime.Key != showKey || index < 0 || index >= a.Episodes.Count)
            {
                DropDeadStreamRow(item.Path, "Open the show again from Sources to continue");
                return;
            }
            await PlaySourceAsync(a.Def, a.Anime, a.Episodes, index, false);
        }

        // what the site's own player sent: mpv sends the same, so the address works outside the page
        void ApplySourceHeaders(SourceStream stream)
        {
            if (player == null) return;
            player.Set("http-header-fields", SourceClient.MpvHeaderList(stream.Headers));
            if (stream.Headers.TryGetValue("Referer", out var referer)) player.Set("referrer", referer);
            if (stream.Headers.TryGetValue("User-Agent", out var ua)) player.Set("user-agent", ua);
            sourceHeadersSet = true;
        }

        // never carry one site's headers or cookies into the next video
        void ClearSourceHeaders()
        {
            sourceHeadersSet = false;
            if (player == null) return;
            player.Set("http-header-fields", "");
            player.Set("referrer", "");
            player.Set("user-agent", "");
            player.Set("stream-lavf-o", "");
            player.Set("demuxer-lavf-o", "");
        }

        void DisposeSources()
        {
            sourceClient = null;
            var f = sourceFetcher;
            sourceFetcher = null;
            if (f != null) Log.Safe(() => f.Dispose());
        }

        public bool SourceHeadersSetForTest => sourceHeadersSet;
    }
}
