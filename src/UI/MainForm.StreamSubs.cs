using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // "Auto-load online subtitles on streams": after a stream loads without subtitles in your language, one is fetched in the
    // background and added to that stream only. Opening anything else, or closing, cancels it.
    sealed partial class MainForm
    {
        CancellationTokenSource streamSubCts;
        StreamMediaId pickedMedia;         // from a Movies & Series pick, until its stream starts
        StreamMediaId playingMedia;        // what the playing stream is, when that is known

        public int StreamSubDelayMs { get; set; } = 1500;     // the source's own files and mpv's track pick go in first
        public Func<string, StreamMediaId, CancellationToken, Task<StreamSubtitles.Found>> StreamSubFetchForTest { get; set; }
        public bool StreamSubLookupRunning => streamSubCts != null;
        public StreamMediaId PlayingMediaForTest => playingMedia;
        public void PickMediaForTest(StreamMediaId media) => pickedMedia = media;

        void CancelStreamSubLookup() => CancelAndDispose(ref streamSubCts);

        // called by OpenInternal before loadingPath moves on: a pick belongs to the next stream that starts, and no other video
        void ClaimPickedMedia(string path, bool isStreamLoad)
        {
            if (!isStreamLoad) playingMedia = null;
            else if (pickedMedia != null) playingMedia = pickedMedia;
            else if (!string.Equals(path, loadingPath, StringComparison.Ordinal)) playingMedia = null;
            pickedMedia = null;
        }

        // hidden by the user, or turned off by the viewing mode (a dub with no signs track)
        bool SubtitlesTurnedOff()
        {
            if (player.Get("sub-visibility") == "no") return true;
            var pick = TrackPicker.Pick(st.Watch, st.AudioLang, st.SubLang, Tracks("audio").Concat(Tracks("sub")).ToList());
            return pick.SetSubs && pick.Subs == null;
        }

        async Task AutoLoadStreamSubtitle(string path)
        {
            CancelStreamSubLookup();
            if (closing || player == null || !st.AutoLoadStreamSubtitles || !IsStream) return;
            var cts = new CancellationTokenSource();
            streamSubCts = cts;
            var ct = cts.Token;
            try
            {
                await Task.Delay(StreamSubDelayMs, ct);
                if (!StillStreaming(path)) return;
                player.Refresh();
                var wanted = StreamSubtitles.WantedLanguages(st.SubLang, st.OnlineSubLang);
                if (!StreamSubtitles.ShouldLookUp(SubtitlesTurnedOff(), Tracks("sub"), wanted)) return;
                bool hadSub = SelectedTrack("sub") != null;
                string name = CurrentDisplayName;
                var found = StreamSubFetchForTest != null
                    ? await StreamSubFetchForTest(name, playingMedia, ct)
                    : await StreamSubtitles.FindAsync(name, playingMedia, wanted, st.OnlineSubHideHi, ct);
                if (found == null || ct.IsCancellationRequested || !StillStreaming(path)) return;
                // meanwhile the user may have hidden subtitles, switched them off, or loaded their own
                player.Refresh();
                if (!StreamSubtitles.ShouldLookUp(SubtitlesTurnedOff(), Tracks("sub"), wanted) || (hadSub && SelectedTrack("sub") == null)) return;

                string file = SubtitleFiles.KeepForStream(found.Path);
                player.Command("sub-add", file, "select", "OpenSubtitles", found.Lang ?? "und");
                if (PlayerFactory != null) player.Refresh();
                if (IsHandleCreated && Visible)
                {
                    string lang = OnlineSubtitles.FriendlyLanguageName(found.Lang);
                    if (lang.Length == 0) lang = Languages.ForTag(found.Lang);
                    Action pop = () =>
                    {
                        if (closing || IsDisposed) return;
                        toast.Dismiss();
                        skipToast.Pop(this, ToastArea(true), string.IsNullOrEmpty(lang) ? "Auto-loaded subtitle" : "Auto-loaded " + lang + " subtitle", "Sync",
                            () => { if (StillStreaming(path)) _ = SyncSubtitlesNow(); });
                    };
                    // the toast is a window: it is shown from the UI thread even if this await came back elsewhere
                    if (InvokeRequired) BeginInvoke(pop); else pop();
                }
                if (st.AutoSyncSubs) _ = SyncAfterStreamSub(path);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Note("stream subtitles: " + ex.GetType().Name); }
            finally { if (streamSubCts == cts) { streamSubCts = null; cts.Dispose(); } }
        }

        // the sync that ran on open had no subtitle (or another one) to work with
        async Task SyncAfterStreamSub(string path)
        {
            await Task.Delay(800);        // mpv applies sub-add a moment later
            if (!StillStreaming(path) || !st.AutoSyncSubs) return;
            player.Refresh();
            if (SelectedTrack("sub") == null) return;
            CancelSubSync();
            await SyncSubtitles(false);
        }
    }
}
