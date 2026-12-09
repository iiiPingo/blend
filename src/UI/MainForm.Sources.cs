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
        List<SourceSubtitle> pendingSourceSubs;       // subtitle files found with the video, added once it starts
        string pendingSubsFor;
        string savedSubVisibility;                    // the subtitle visibility before a source's files turned subtitles on, put back afterwards
        string sourceReferer, sourceOrigin;                        // what the playing source's video was asked for with: for the log when it fails to load
        IDictionary<string, string> sourceHeaders;                 // all of them, and the DoH proxy: subtitle sync reads the stream the way mpv does
        string sourceProxy;
        ISourceFetcher sourceFetcher;
        SourceClient sourceClient;
        CancellationTokenSource resolvingSource;     // the page for a source episode is being searched for (no file is loaded yet, so closing the player must still stop it)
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
        // The show's title without its badges ("(2023)", "[Sub]", "12 eps"), and with nothing in it that a file-name reader would take for
        // a folder, an extension or an illegal character ("Fate/Zero", "Dr. Stone"): this name is what AniSkip, Discord and the lists read.
        string SourceDisplayName(SourceAnime a, SourceEpisode ep)
        {
            string title = SourceClient.PathSafe(SourceClient.CleanTitle(a.Name(st.AnimeTitle)));
            if (title.Length == 0) title = "Episode";
            return ep.Number > 0 ? title + " - " + ep.Number.ToString("00", CultureInfo.InvariantCulture) : title + (string.IsNullOrEmpty(ep.Title) ? "" : " - " + SourceClient.PathSafe(ep.Title));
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
            // the episode that was playing is let go now, not when the next one loads: its connection to the old CDN closes at once,
            // and nothing keeps downloading while the next page is searched for
            bool stopped = StopForNextEpisode();
            ShowStreamStatus("Finding the video...");
            SourceStream stream;
            resolvingSource = cts;
            try { stream = await SourcesClient.ResolveAsync(def, eps[index], cts.Token); }
            catch (OperationCanceledException)
            {
                // (a newer episode owns the status line, and the stream state, now)
                if (ReferenceEquals(streamCts, cts) || streamCts == null) { HideStreamStatus(); if (stopped) ResetStreamState(dropTorrent: true); }
                return;
            }
            catch (Exception ex)
            {
                Log.Note("Sources: couldn't open an episode (" + ex.GetType().Name + "): " + ex.Message);
                if (ReferenceEquals(streamCts, cts) || streamCts == null)
                {
                    HideStreamStatus();
                    if (stopped) ResetStreamState(dropTorrent: true);     // the old episode was let go: nothing may still describe it
                }
                if (!closing) ShowToast(ex is SourceException ? ex.Message : "Couldn't open that episode");
                return;
            }
            finally { if (ReferenceEquals(resolvingSource, cts)) resolvingSource = null; }
            if (cts.IsCancellationRequested || closing) return;
            // The subtitle files the page named are downloaded now, with the headers of the page that asked for them (an empty answer or a
            // web page is skipped), and attached to mpv as local files once the video has loaded.
            if (stream.Subtitles.Count > 0)
            {
                try
                {
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                    {
                        limit.CancelAfter(SubtitlePrefetchMs);
                        try { stream.Subtitles = await SubtitleFiles.PrefetchAsync(stream.Subtitles, stream.Headers, limit.Token); }
                        catch (OperationCanceledException) { if (cts.IsCancellationRequested) return; Log.Note("Sources: the subtitle files took too long to download; the episode starts without them"); stream.Subtitles = new List<SourceSubtitle>(); }
                    }
                }
                catch (ObjectDisposedException) { return; }       // a newer episode took over
                if (cts.IsCancellationRequested || closing) return;
            }
            HideStreamStatus();
            if (!rebuild && !ReferenceEquals(activeSource, owner)) { Log.Note("Sources: an episode was found after the stream was closed or replaced"); return; }     // the stream was closed or replaced while the page loaded

            if (!stopped) SaveResumeProgress();      // (after a stop the player has nothing to report: its progress was saved before it)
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
            pendingSourceSubs = stream.Subtitles; pendingSubsFor = stream.Url;
            await ApplyDnsRelayIfNeededAsync(stream.Url);
            if (closing || !IsStream || streamQueuePath != key) { Log.Note("Sources: the episode was closed or replaced before it could start"); return; }         // closed or replaced while the name was being checked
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
            // mpv's own option, hyphen not underscore: a "http_proxy=" key inside the lavf option lists is ignored. It covers HLS segments too.
            player.Set("http-proxy", proxy);
            sourceProxy = proxy;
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
            // one list entry per header, appended as it is (no splitting on commas inside a value such as a cookie), then the loadfile
            player.Set("http-header-fields", "");
            foreach (var line in SourceClient.MpvHeaderLines(stream.Headers)) player.Command("change-list", "http-header-fields", "append", line);
            sourceReferer = stream.Headers.TryGetValue("Referer", out var referer) ? referer : null;
            sourceOrigin = stream.Headers.TryGetValue("Origin", out var origin) ? origin : null;
            if (sourceReferer != null) player.Set("referrer", sourceReferer);
            if (stream.Headers.TryGetValue("User-Agent", out var ua)) player.Set("user-agent", ua);
            sourceHeaders = stream.Headers;
            sourceHeadersSet = true;
        }

        // never carry one site's headers or cookies into the next video
        void ClearSourceHeaders()
        {
            sourceHeadersSet = false;
            sourceReferer = sourceOrigin = null;
            sourceHeaders = null; sourceProxy = null;
            pendingSourceSubs = null; pendingSubsFor = null;
            if (player == null) return;
            // the stream's subtitle choices end with it: the user's own languages, and the visibility it had before
            Languages.Apply(player, st.Watch, st.AudioLang, st.SubLang);
            if (savedSubVisibility != null) { player.Set("sub-visibility", savedSubVisibility); savedSubVisibility = null; }
            player.Set("http-header-fields", "");
            player.Set("referrer", "");
            player.Set("user-agent", "");
            player.Set("http-proxy", "");
        }

        void DisposeSources()
        {
            sourceClient = null;
            var f = sourceFetcher;
            sourceFetcher = null;
            if (f != null) Log.Safe(() => f.Dispose());
        }

        // closing the player while "Finding the video..." is still showing: nothing is loaded, but the search for the page must stop,
        // or it keeps the browser busy and starts a video the user closed
        void StopSourceResolve()
        {
            if (resolvingSource == null) return;
            CancelAndDispose(ref streamCts);
            resolvingSource = null;
            HideStreamStatus();
        }

        // saves where the playing episode is, then unloads it; false when nothing is playing
        bool StopForNextEpisode()
        {
            if (player == null || !player.State.HasFile) return false;
            SaveResumeProgress();
            CancelSubSync();
            CancelStreamSubLookup();
            player.Command("stop");
            return true;
        }

        // The subtitle files the page asked for go to mpv as soon as its video has loaded (the video's own Referer and headers are still
        // set, which is what a protected subtitle host wants). One is picked by Blend's language preference ("auto"), subtitles are on,
        // and they show in the Subtitles menu with the video's own (embedded or HLS) tracks, which mpv lists itself.
        void AddSourceSubtitles(string loadedPath)
        {
            var subs = pendingSourceSubs;
            if (subs == null || subs.Count == 0 || player == null || !IsStream || !string.Equals(loadedPath, pendingSubsFor, StringComparison.OrdinalIgnoreCase)) return;
            pendingSourceSubs = null;
            // the first English one (else the first) is selected; the rest are only added
            int pick = SourceClient.PickSubtitle(subs);
            for (int i = 0; i < subs.Count; i++)
            {
                string label = !string.IsNullOrWhiteSpace(subs[i].Label) ? subs[i].Label.Trim() : SourceClient.SubtitleTitle(subs[i].Url);
                string file = subs[i].LocalPath ?? subs[i].Url;         // the downloaded copy
                if (file == null || file.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) continue;     // a blob: address means nothing to mpv
                if (string.IsNullOrWhiteSpace(subs[i].Lang)) player.Command("sub-add", file, i == pick ? "select" : "auto", label);
                else player.Command("sub-add", file, i == pick ? "select" : "auto", label, subs[i].Lang.Trim());
            }
            player.Set("slang", "en,eng,English");
            // subtitles the user hid stay hidden (and nothing is forced on below)
            string visible = player.Get("sub-visibility");
            if (visible == "no") subtitlesHidden = true;
            else { savedSubVisibility = savedSubVisibility ?? visible ?? "yes"; player.Set("sub-visibility", "yes"); subtitlesHidden = false; }
            Log.Note("Sources: added " + subs.Count.ToString(CultureInfo.InvariantCulture) + " subtitle track(s) the page offered");
            _ = EnsureSubtitleSelectedAsync();
        }

        // mpv applies sub-add a moment later: if no subtitle is on by then, the first one is
        async Task EnsureSubtitleSelectedAsync()
        {
            await Task.Delay(SubtitleSelectCheckMs);
            if (closing || player == null || !IsStream) return;
            player.Refresh();       // the Subtitles menu is read from mpv's track list: it is brought up to date now that the files are in
            string sid = player.Get("sid");
            if (!subtitlesHidden && (string.IsNullOrEmpty(sid) || sid == "no") && Tracks("sub").Count > 0) player.Set("sid", "1");
            bar?.Invalidate();
        }

        const int SubtitlePrefetchMs = 5000;
        bool subtitlesHidden;

        public int SubtitleSelectCheckMs { get; set; } = 700;

        // " | referer=..." for the log line when a source's video won't load (the address itself is in that line already; cookies never are)
        string SourceFailureNote() => IsStream && sourceHeadersSet ? " | referer=" + (sourceReferer ?? "(none)") + " | origin=" + (sourceOrigin ?? "(none)") : "";

        public bool SourceHeadersSetForTest => sourceHeadersSet;
        public bool SourceResolvingForTest => resolvingSource != null;
    }
}
