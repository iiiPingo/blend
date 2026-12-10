using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // The season-pack episode picker inside the stream window: reading a torrent's file list and handing the choice back.
    sealed partial class StreamForm
    {
        // the player lists a torrent's files (it owns the engine), and lets go of one that was only looked at
        public Func<string, CancellationToken, Task<TorrInfo>> TorrentLister { get; set; }
        public Action<string> TorrentRelease { get; set; }

        sealed partial class View
        {
            BatchPickerPanel picker;
            CancellationTokenSource pickerCts;
            TorrInfo pickerTorrent;
            DebridTorrent pickerDebrid;
            string pickerLink, pickerTitle;

            static bool IsTorrentLink(string link) =>
                TorrEngine.IsMagnet(link) || TorrEngine.IsTorrentFile(link) || TorrEngine.IsTorrentUrl(link);

            bool CanListEpisodes(string link) => f.TorrentLister != null && !string.IsNullOrWhiteSpace(link);

            // fallback: opened by a Download click, so a torrent with a single video carries on the usual way
            void OpenEpisodePicker(string link, string title, bool forceP2p, Action fallback)
            {
                CloseEpisodePicker();
                hint.Cancel();
                PopupMenu.CloseCurrent();
                var cts = new CancellationTokenSource();
                pickerCts = cts;
                pickerLink = link;

                var panel = new BatchPickerPanel(s) { Dock = DockStyle.Fill };
                panel.ShowLoading(title ?? "Choose episodes");
                panel.BackRequested += () => { CloseEpisodePicker(); FocusActiveInput(); };
                panel.Chosen += SubmitEpisodes;
                picker = panel;
                Controls.Add(panel);
                panel.BringToFront();
                panel.Focus();
                panel.SlideIn();

                int next = activeTab == StreamTab.Nyaa && rssContextEntry != null ? rssContextEntry.NextEpisode : 0;
                _ = LoadEpisodesAsync(panel, link, title, forceP2p, next, fallback, cts.Token);
            }

            async Task LoadEpisodesAsync(BatchPickerPanel panel, string link, string title, bool forceP2p, int nextEpisode, Action fallback, CancellationToken ct)
            {
                bool useDebrid = !forceP2p && f.st.HasDebrid && (TorrEngine.IsMagnet(link) || TorrEngine.IsTorrentFile(link));
                var lister = f.TorrentLister;
                var release = f.TorrentRelease;
                TorrInfo info = null;
                DebridTorrent torrent = null;
                string failure = null;
                try
                {
                    if (useDebrid)
                    {
                        var res = await f.debrid.ResolveTorrentAsync(f.st.DebridProvider, f.st.DebridApiKey, link.Trim(), ct);
                        if (res.IsOk) torrent = res.Value;
                        if (torrent == null)
                            failure = !string.IsNullOrWhiteSpace(res.Message) ? res.Message : DebridClient.ProviderDisplayName(f.st.DebridProvider) + " could not resolve this torrent";
                    }
                    else info = await lister(link, ct);
                }
                catch { failure = "Couldn't read the file list"; }

                if (IsDisposed || ct.IsCancellationRequested || picker != panel)
                {
                    if (info != null) release?.Invoke(info.Hash);
                    return;
                }

                var list = BatchPlan.Build(info != null ? BatchPlan.Files(info) : BatchPlan.Files(torrent));
                if (fallback != null && list.Count <= 1)
                {
                    CloseEpisodePicker();
                    // the debrid service already said no: say why instead of asking it again
                    if (useDebrid && failure != null) ShowInlineToast(failure + (activeTab == StreamTab.Nyaa ? " (right-click for P2P)" : ""));
                    else fallback();
                    return;
                }
                if (failure != null) { panel.ShowMessage(failure); return; }

                pickerTorrent = info;
                pickerDebrid = torrent;
                string own = info != null ? info.Title : torrent?.Title;
                pickerTitle = !string.IsNullOrWhiteSpace(own) ? own : title;
                panel.ShowEpisodes(pickerTitle ?? "Choose episodes", list, nextEpisode);
            }

            void SubmitEpisodes(DownloadMode mode, BatchEpisode clicked)
            {
                var panel = picker;
                if (panel == null || (pickerTorrent == null && pickerDebrid == null)) return;
                var chosen = panel.Episodes.Where(e => e.Checked || e == clicked).ToList();
                if (chosen.Count == 0) return;
                var batch = new BatchPick
                {
                    FolderName = BatchPlan.SafeFolder(pickerTitle),
                    Torrent = pickerTorrent,
                    Debrid = pickerDebrid,
                    Episodes = chosen,
                    Play = mode == DownloadMode.DownloadOnly ? null : clicked ?? chosen[0],
                };
                string link = pickerLink;
                CloseEpisodePicker(release: false);          // the player takes the torrent over
                f.PickStreamAndClose(new StreamPick
                {
                    Url = link,
                    Mode = mode,
                    DownloadAndSave = mode == DownloadMode.StreamAndDownload,
                    ForceP2P = batch.Debrid == null,
                    Batch = batch,
                });
            }

            void CloseEpisodePicker(bool release = true)
            {
                var panel = picker;
                if (panel == null) return;
                picker = null;
                CancelCts(ref pickerCts);
                if (release && pickerTorrent != null) f.TorrentRelease?.Invoke(pickerTorrent.Hash);
                pickerTorrent = null;
                pickerDebrid = null;
                Controls.Remove(panel);
                panel.Dispose();
                Invalidate();
            }

            // right-click on the Magnet / File tab: the link in the box, or the recent one under the pointer
            void OpenMagnetContextMenu(Point p)
            {
                int row = showingRecent ? RowAt(p) : -1;
                string link = row >= 0 && row < recent.Count ? recent[row].Link : magnetBox.Text;
                link = (link ?? "").Trim();
                if (link.Length == 0) return;
                hint.Cancel();
                var rows = new List<PopupItem>
                {
                    new PopupItem { Text = "Play stream", Click = () => { magnetBox.Text = link; SubmitMagnet(false); } },
                    new PopupItem { Text = "Download & Stream", Click = () => { magnetBox.Text = link; SubmitMagnet(true); } },
                };
                if (CanListEpisodes(link) && IsTorrentLink(link))
                    rows.Add(new PopupItem { Text = "Select episodes...", Click = () => { magnetBox.Text = link; RecordLink(link); OpenEpisodePicker(link, null, false, null); } });
                new PopupMenu(s, rows, 4, S(196)).OpenAt(this, new Rectangle(p, new Size(1, 1)), "magnetctx");
            }
        }
    }
}
