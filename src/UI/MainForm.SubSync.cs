using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Auto subtitle sync in the player: on open when the setting is on (quiet unless it moves something), or from
    // "Auto-sync now" in the Subtitles popup (always says what it found). Opening another video or closing stops it.
    sealed partial class MainForm
    {
        CancellationTokenSource syncCts;
        public Toast NoteToastForTest => toast;
        public bool SubSyncRunning => syncCts != null;

        // test hook: what ffmpeg and the analysis would give, without running them
        public Func<string, MediaTrack, Task<SubSync.Result>> SubSyncOverrideForTest { get; set; }

        void CancelSubSync()
        {
            var c = syncCts;
            syncCts = null;
            if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
        }

        MediaTrack SelectedTrack(string type) => Tracks(type).FirstOrDefault(t => t.Selected);

        // after a video loads: wait for the track picks to settle, then go if a subtitle track is on
        async Task AutoSyncAfterLoad(string path)
        {
            await Task.Delay(1200);
            if (closing || player == null || !st.AutoSyncSubs || player.State.Path != path) return;
            if (SelectedTrack("sub") == null) return;
            await SyncSubtitles(false);
        }

        public Task SyncSubtitlesNow() => SyncSubtitles(true);

        async Task SyncSubtitles(bool manual)
        {
            if (player == null || closing) return;
            if (syncCts != null) { if (manual) ShowToast("Already syncing subtitles"); return; }
            string path = player.State.Path;
            var sub = SelectedTrack("sub");
            if (string.IsNullOrEmpty(path) || sub == null) { if (manual) ShowToast("Turn on a subtitle track first"); return; }
            if (SubSyncOverrideForTest == null && !sub.External && !SubSyncRun.TextCodec(sub.Codec))
            {
                if (manual) ShowToast("Picture subtitles can't be auto-synced");
                return;
            }
            var audio = SelectedTrack("audio");
            int sid = sub.Id;
            var cts = new CancellationTokenSource();
            syncCts = cts;
            if (manual) ShowToast("Syncing subtitles...");
            SubSync.Result r = null;
            bool failed = false;
            try
            {
                if (SubSyncOverrideForTest != null) r = await SubSyncOverrideForTest(path, sub);
                else
                {
                    string ffmpeg = tools.FindFfmpeg();
                    if (ffmpeg == null)
                    {
                        ShowToast("Getting ffmpeg for subtitle sync");
                        ffmpeg = await tools.EnsureFfmpegAsync(p => { }, cts.Token);
                    }
                    if (ffmpeg == null) failed = true;
                    else
                    {
                        string text = await SubSyncRun.SubtitleTextAsync(ffmpeg, path, sub, cts.Token);
                        string audioFile = audio != null && audio.External && System.IO.File.Exists(audio.ExternalFile) ? audio.ExternalFile : path;
                        int audioFf = audio != null && !audio.External ? audio.FfIndex : -1;
                        r = await SubSyncRun.DetectAsync(ffmpeg, audioFile, audioFf, text, cts.Token);
                        if (r != null && !string.IsNullOrEmpty(r.Reason) && TrackPicker.IsSignsOnly(sub))
                            r.Reason = "This subtitle track looks like signs and songs only";
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Note("subsync: " + ex.Message); failed = true; }
            finally { if (syncCts == cts) { syncCts = null; cts.Dispose(); } }
            if (cts.IsCancellationRequested || closing || player == null) return;
            // the same video and the same subtitle track as when it started
            if (player.State.Path != path || SelectedTrack("sub")?.Id != sid) return;
            Log.Note("subsync: " + (r?.ToString() ?? "no result"));

            double before = Delay("sub-delay");
            double? target = SubSync.Decide(failed ? null : r, before, out string message);
            if (target == null) { if (manual) ShowToast(message); return; }

            player.Set("sub-delay", target.Value.ToString("0.###", CultureInfo.InvariantCulture));
            if (!IsHandleCreated || !Visible) return;
            toast.Dismiss();
            string back = before.ToString("0.###", CultureInfo.InvariantCulture);
            skipToast.Pop(this, ToastArea(true), message, "Undo",
                () => { if (player?.State.Path == path) player.Set("sub-delay", back); });
        }
    }
}
