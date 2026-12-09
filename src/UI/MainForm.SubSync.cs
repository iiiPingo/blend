using System;
using System.Collections.Generic;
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

        // ---------------------------------------------------------------- the second subtitle
        MediaTrack secondWanted;                       // carried to the next video that has the same track

        void SetSecondarySub(MediaTrack t)
        {
            if (player == null) return;
            secondWanted = t;
            player.Set(PlayerSubs.Secondary, t == null ? "no" : t.Id.ToString(CultureInfo.InvariantCulture));
            if (t != null) player.Set("secondary-sub-visibility", "yes");
        }

        // mpv won't give one track both places: picking the second one as the main one frees it first
        void SetMainSub(string sid)
        {
            if (player == null) return;
            if (player.SecondarySid() == sid && sid != "no") SetSecondarySub(null);
            player.Set("sid", sid);
        }

        void CarrySecondarySub(int mainId)
        {
            if (secondWanted != null) SetSecondarySub(TrackPicker.SameSubtitle(secondWanted, Tracks("sub"), mainId));
        }

        // ---------------------------------------------------------------- offsets remembered per folder
        readonly SubOffsetStore subOffsets = new SubOffsetStore(Paths.SubOffsets);

        static bool Shifted(double delay) => Math.Abs(delay) > 0.0005;

        void StepSubDelay(double? by, PageTurn turn, Action back)
        {
            if (player == null) return;
            bool had = Shifted(Delay("sub-delay"));
            double now = 0;
            if (by.HasValue) now = Subtitles.Nudge(player, "sub-delay", by.Value);
            else ResetDelay("sub-delay");
            if (had != Shifted(now)) turn?.Invoke(SubsPage(turn, back, now), true);     // the folder row comes or goes
        }

        void AddFolderOffsetRows(List<PopupItem> list, double delay)
        {
            if (IsStream) return;
            string folder = player?.State.HasFile == true ? SubOffsetStore.FolderOf(player.State.Path) : null;
            if (folder == null) return;
            if (Shifted(delay))
                list.Add(new PopupItem { Text = "Apply offset to this folder", Detail = Subtitles.SubDelayText(delay), Click = () => SaveFolderOffset(folder, delay) });
            double? saved = subOffsets.Get(folder);
            if (saved.HasValue)
                list.Add(new PopupItem { Text = "Clear folder offset", Detail = Subtitles.SubDelayText(saved.Value), Click = () => ClearFolderOffset(folder) });
        }

        void SaveFolderOffset(string folder, double delay) =>
            ShowToast(subOffsets.Set(folder, delay) ? "Saved " + Subtitles.SubDelayText(delay) + " offset for this folder" : "Couldn't save the offset");

        void ClearFolderOffset(string folder)
        {
            if (!subOffsets.Remove(folder)) { ShowToast("Couldn't clear the offset"); return; }
            ResetDelay("sub-delay");
            ShowToast("Folder offset cleared");
        }

        // on every new video: true when its folder has a saved offset, now applied
        bool ApplyFolderSubOffset(string path)
        {
            double? saved = subOffsets.Get(SubOffsetStore.FolderOf(path));
            if (!saved.HasValue || player == null) return false;
            player.Set("sub-delay", saved.Value.ToString("0.###", CultureInfo.InvariantCulture));
            ShowToast("Folder sub offset: " + Subtitles.SubDelayText(saved.Value));
            return true;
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

        // a stream: a few minutes of audio around where it is playing, read with the same headers mpv was given
        async Task<SubSync.Result> DetectStreamSync(string ffmpeg, string url, MediaTrack sub, MediaTrack audio, CancellationToken ct)
        {
            double position = player.State.Position, duration = player.State.Duration;
            string text = null;
            if (sub.External)
            {
                text = await SubSyncRun.SubtitleTextAsync(ffmpeg, url, sub, ct);
                if (text == null) return new SubSync.Result { Reason = "Couldn't read this subtitle file" };
            }
            var source = new SubSyncRun.StreamSource { Url = url, Headers = sourceHeaders, Proxy = sourceProxy };
            int audioFf = audio != null && !audio.External ? audio.FfIndex : -1;
            if (audio != null && audio.External && SubSyncRun.IsHttp(audio.ExternalFile)) source.Url = audio.ExternalFile;
            var r = await SubSyncRun.DetectStreamAsync(ffmpeg, source, audioFf, sub, text, position, duration, ct);
            if (r != null && !string.IsNullOrEmpty(r.Reason) && TrackPicker.IsSignsOnly(sub))
                r.Reason = "This subtitle track looks like signs and songs only";
            return r;
        }

        async Task SyncSubtitles(bool manual)
        {
            if (player == null || closing) return;
            bool stream = IsStream;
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
                    else if (stream) r = await DetectStreamSync(ffmpeg, path, sub, audio, cts.Token);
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
            catch (Exception ex) { Log.Note("subsync: " + (stream ? ex.GetType().Name : ex.Message)); failed = true; }     // (never a stream's address)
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
