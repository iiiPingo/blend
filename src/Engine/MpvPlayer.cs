using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // The real player: libmpv drawing into Blend's video panel (wid). No mpv.conf, no scripts, no OSC,
    // no built-in key or mouse bindings: only Blend's own controls exist.
    sealed class MpvPlayer : IPlayer
    {
        IntPtr ctx;
        readonly SynchronizationContext ui;
        readonly Thread events;
        volatile bool closing;
        int statePosted;
        bool eofSignalled;
        public PlayState State { get; } = new PlayState();
        public event Action StateChanged, FileLoaded, PlaybackRestart, SeekCompleted, EndOfFile;
        public event Action<string> FileFailed;
        const ulong SeekReplyId = 0x5345454BUL; // "SEEK"
        const ulong FrameReplyBase = 1UL << 40;  // one id per saved frame, above anything else
        long frameSeq;
        readonly ConcurrentDictionary<ulong, TaskCompletionSource<bool>> frameWaits = new ConcurrentDictionary<ulong, TaskCompletionSource<bool>>();

        // the options every Blend player starts with (kept in one list so the tests can check them)
        public static string[,] Options(long wid, int volume) => new string[,]
        {
            { "wid", wid.ToString(CultureInfo.InvariantCulture) },
            { "config", "no" },
            { "load-scripts", "no" },
            { "osc", "no" },
            { "input-default-bindings", "no" },
            { "input-builtin-bindings", "no" },
            { "input-vo-keyboard", "no" },
            { "input-cursor", "no" },
            { "input-media-keys", "no" },        // media keys come in through Windows' media controls (SMTC) instead
            { "cursor-autohide", "no" },
            { "osd-level", "0" },
            { "terminal", "no" },
            { "vo", "gpu-next" },
            { "gpu-api", "d3d11" },
            { "hwdec", "auto-safe" },
            { "volume-max", "150" },
            { "volume", Math.Max(0, Math.Min(150, volume)).ToString(CultureInfo.InvariantCulture) },
            { "keep-open", "yes" },
            { "idle", "yes" },
            { "force-window", "yes" },
            { "background-color", "#000000" },
            { "tone-mapping", "auto" },
            { "hdr-compute-peak", "auto" },
            { "target-colorspace-hint", "yes" },
            { "screenshot-format", "png" },
            { "secondary-sid", "no" },           // a second subtitle only when picked in the Subtitles popup
            { "sub-auto", "fuzzy" },
            { "sub-file-paths", "Subs;subs;Subtitles;subtitles;Sub;sub" },
            { "sub-ass-override", "no" },        // styled .ASS typesetting stays as written (Force style on .ASS changes this)
            { "sub-use-margins", "yes" },        // plain subtitles can sit in the black bars
            { "ytdl", "no" },
        };

        MpvPlayer(SynchronizationContext ui)
        {
            this.ui = ui;
            events = new Thread(EventLoop) { IsBackground = true, Name = "BlendMpvEvents" };
        }

        // null + error when libmpv can't start (missing or broken dll, no GPU...)
        public static MpvPlayer Create(IntPtr videoWindow, int volume, SynchronizationContext ui, out string error)
        {
            error = null;
            try
            {
                if (!LibMpv.Load(Paths.LibMpv, out error)) return null;
                var p = new MpvPlayer(ui);
                p.ctx = LibMpv.mpv_create();
                if (p.ctx == IntPtr.Zero) { error = "libmpv didn't start"; return null; }
                var opts = Options(videoWindow.ToInt64(), volume);
                for (int i = 0; i < opts.GetLength(0); i++)
                {
                    int r = LibMpv.SetOption(p.ctx, opts[i, 0], opts[i, 1]);
                    if (r < 0) Log.Note("mpv option " + opts[i, 0] + "=" + opts[i, 1] + ": " + LibMpv.Error(r));
                }
                int init = LibMpv.mpv_initialize(p.ctx);
                if (init < 0) { error = "libmpv: " + LibMpv.Error(init); LibMpv.mpv_terminate_destroy(p.ctx); p.ctx = IntPtr.Zero; return null; }
                p.ObserveAll();
                p.events.Start();
                return p;
            }
            catch (DllNotFoundException) { error = "libmpv-2.dll is missing"; return null; }
            catch (EntryPointNotFoundException) { error = "libmpv-2.dll is too old"; return null; }
            catch (Exception ex) { Log.Crash(ex); error = ex.Message; return null; }
        }

        enum Prop : ulong { Pause = 1, Position, Duration, Title, Path, Volume, Mute, Eof, Idle, DW, DH, Chapters, Speed, Tracks, Seeking }

        void ObserveAll()
        {
            LibMpv.Observe(ctx, (ulong)Prop.Pause, "pause", LibMpv.FmtFlag);
            LibMpv.Observe(ctx, (ulong)Prop.Position, "time-pos", LibMpv.FmtDouble);
            LibMpv.Observe(ctx, (ulong)Prop.Duration, "duration", LibMpv.FmtDouble);
            LibMpv.Observe(ctx, (ulong)Prop.Title, "media-title", LibMpv.FmtString);
            LibMpv.Observe(ctx, (ulong)Prop.Path, "path", LibMpv.FmtString);
            LibMpv.Observe(ctx, (ulong)Prop.Volume, "volume", LibMpv.FmtDouble);
            LibMpv.Observe(ctx, (ulong)Prop.Mute, "mute", LibMpv.FmtFlag);
            LibMpv.Observe(ctx, (ulong)Prop.Eof, "eof-reached", LibMpv.FmtFlag);
            LibMpv.Observe(ctx, (ulong)Prop.Idle, "idle-active", LibMpv.FmtFlag);
            LibMpv.Observe(ctx, (ulong)Prop.DW, "dwidth", LibMpv.FmtInt64);
            LibMpv.Observe(ctx, (ulong)Prop.DH, "dheight", LibMpv.FmtInt64);
            // like the track list: only the nudge, so two episodes with the same number of chapters still update
            LibMpv.Observe(ctx, (ulong)Prop.Chapters, "chapter-list", LibMpv.FmtNone);
            LibMpv.Observe(ctx, (ulong)Prop.Speed, "speed", LibMpv.FmtDouble);
            // no value wanted, just the nudge: the list is read again when tracks appear or the picked one changes
            LibMpv.Observe(ctx, (ulong)Prop.Tracks, "track-list", LibMpv.FmtNone);
            LibMpv.Observe(ctx, (ulong)Prop.Tracks, "aid", LibMpv.FmtNone);
            LibMpv.Observe(ctx, (ulong)Prop.Tracks, "sid", LibMpv.FmtNone);
            LibMpv.Observe(ctx, (ulong)Prop.Tracks, "secondary-sid", LibMpv.FmtNone);
            LibMpv.Observe(ctx, (ulong)Prop.Seeking, "seeking", LibMpv.FmtFlag);
        }

        void EventLoop()
        {
            try
            {
                while (!closing)
                {
                    IntPtr ev = LibMpv.mpv_wait_event(ctx, -1);
                    if (ev == IntPtr.Zero) continue;
                    int id = Marshal.ReadInt32(ev, 0);
                    if (id == LibMpv.EvNone) continue;
                    if (id == LibMpv.EvShutdown) break;
                    if (id == LibMpv.EvPropertyChange) OnProperty((Prop)(ulong)Marshal.ReadInt64(ev, 8), Marshal.ReadIntPtr(ev, 16));
                    else if (id == LibMpv.EvFileLoaded)
                    {
                        // Populate path, duration, chapters, and tracks on the event thread so UI never blocks
                        lock (State) eofSignalled = false;
                        Refresh();
                        Post(() => FileLoaded?.Invoke());
                    }
                    else if (id == LibMpv.EvPlaybackRestart)
                    {
                        lock (State) State.Seeking = false;
                        Post(() => { PlaybackRestart?.Invoke(); SeekCompleted?.Invoke(); });
                    }
                    else if (id == LibMpv.EvCommandReply)
                    {
                        int err = Marshal.ReadInt32(ev, 4);
                        ulong reply = (ulong)Marshal.ReadInt64(ev, 8);
                        if (frameWaits.TryRemove(reply, out var frame)) frame.TrySetResult(err >= 0);
                        if (reply == SeekReplyId && err < 0)
                            Post(() => SeekCompleted?.Invoke());
                    }
                    else if (id == LibMpv.EvEndFile)
                    {
                        // mpv_event_end_file: int reason (0 = eof, 4 = error), int error (mpv_error < 0)
                        IntPtr data = Marshal.ReadIntPtr(ev, 16);
                        if (data != IntPtr.Zero)
                        {
                            int reason = Marshal.ReadInt32(data, 0);
                            if (reason == 0)
                            {
                                bool fire;
                                lock (State) { fire = !eofSignalled; eofSignalled = true; }
                                if (fire) Post(() => EndOfFile?.Invoke());
                            }
                            else if (reason == 4)
                            {
                                int err = Marshal.ReadInt32(data, 4);
                                string msg = err < 0 ? LibMpv.Error(err) : "could not open file";
                                Post(() => FileFailed?.Invoke(msg));
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { if (!closing) Log.Crash(ex); }
        }

        void OnProperty(Prop id, IntPtr data)
        {
            // mpv_event_property: char* name; int format; void* data
            int format = Marshal.ReadInt32(data, IntPtr.Size);
            IntPtr v = Marshal.ReadIntPtr(data, IntPtr.Size * 2);
            bool has = format != LibMpv.FmtNone && v != IntPtr.Zero;
            var s = State;
            // lists are read before taking the lock: asking mpv while holding it could stall the window thread
            List<double> chapters = null;
            List<string> titles = null;
            List<MediaTrack> tracks = null;
            if (id == Prop.Chapters) chapters = ReadChapters(n => LibMpv.GetProperty(ctx, n), out titles);
            else if (id == Prop.Tracks) tracks = ReadTracks(n => LibMpv.GetProperty(ctx, n));
            bool seekDone = false;
            bool fireEof = false;
            lock (s)
                switch (id)
                {
                    case Prop.Pause: s.Paused = has && Marshal.ReadInt32(v) != 0; break;
                    case Prop.Position: s.Position = has ? Dbl(v) : 0; break;
                    case Prop.Duration: s.Duration = has ? Dbl(v) : 0; break;
                    case Prop.Title: s.Title = has ? LibMpv.FromU8(Marshal.ReadIntPtr(v)) : null; break;
                    case Prop.Path: s.Path = has ? LibMpv.FromU8(Marshal.ReadIntPtr(v)) : null; break;
                    case Prop.Volume: if (has) s.Volume = Dbl(v); break;
                    case Prop.Mute: s.Muted = has && Marshal.ReadInt32(v) != 0; break;
                    case Prop.Eof:
                        bool nowEof = has && Marshal.ReadInt32(v) != 0;
                        // With keep-open=yes, libmpv sets eof-reached=yes instead of emitting MPV_EVENT_END_FILE.
                        if (ShouldFireEof(s.Eof, nowEof, s.HasFile, eofSignalled)) { eofSignalled = true; fireEof = true; }
                        else if (!nowEof) eofSignalled = false;
                        s.Eof = nowEof;
                        break;
                    case Prop.Idle: s.Idle = has && Marshal.ReadInt32(v) != 0; break;
                    case Prop.DW: s.VideoW = has ? (int)Marshal.ReadInt64(v) : 0; break;
                    case Prop.DH: s.VideoH = has ? (int)Marshal.ReadInt64(v) : 0; break;
                    case Prop.Chapters: SetChapters(chapters, titles); break;
                    case Prop.Speed: if (has) s.Speed = Dbl(v); break;
                    case Prop.Tracks: s.Tracks.Clear(); s.Tracks.AddRange(tracks); break;
                    case Prop.Seeking:
                        bool nowSeeking = has && Marshal.ReadInt32(v) != 0;
                        if (s.Seeking && !nowSeeking) seekDone = true;
                        s.Seeking = nowSeeking;
                        break;
                }
            if (seekDone) Post(() => SeekCompleted?.Invoke());
            // one post at a time: the UI reads the newest state when it runs
            if (Interlocked.Exchange(ref statePosted, 1) == 0)
                Post(() => { Interlocked.Exchange(ref statePosted, 0); StateChanged?.Invoke(); });
            if (fireEof) Post(() => EndOfFile?.Invoke());
        }

        internal static bool ShouldFireEof(bool wasEof, bool nowEof, bool hasFile, bool alreadySignalled) =>
            nowEof && !wasEof && hasFile && !alreadySignalled;

        // chapter times and names through plain property reads (pure over the reader, tested)
        public static List<double> ReadChapters(Func<string, string> get, out List<string> titles)
        {
            var list = new List<double>();
            titles = new List<string>();
            if (!int.TryParse(get("chapter-list/count"), out int count)) return list;
            for (int i = 0; i < count && i < 500; i++)
            {
                if (!double.TryParse(get("chapter-list/" + i + "/time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double t)) continue;
                list.Add(t);
                titles.Add(get("chapter-list/" + i + "/title"));
            }
            return list;
        }

        // callers hold the State lock
        void SetChapters(List<double> times, List<string> titles)
        {
            State.Chapters.Clear(); State.Chapters.AddRange(times);
            State.ChapterTitles.Clear(); State.ChapterTitles.AddRange(titles);
        }

        public void Refresh()
        {
            if (ctx == IntPtr.Zero || closing) return;
            string path = Get("path");
            double.TryParse(Get("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out double position);
            double.TryParse(Get("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double duration);
            var chapters = ReadChapters(Get, out var titles);
            var tracks = ReadTracks(Get);
            lock (State)
            {
                if (path != null) { State.Path = path; State.Idle = false; }
                State.Position = position;
                if (duration > 0) State.Duration = duration;
                SetChapters(chapters, titles);
                State.Tracks.Clear(); State.Tracks.AddRange(tracks);
            }
        }

        // mpv's track-list through plain property reads (pure over the reader, tested)
        public static List<MediaTrack> ReadTracks(Func<string, string> get)
        {
            var list = new List<MediaTrack>();
            if (!int.TryParse(get("track-list/count"), out int count)) return list;
            string second = get(PlayerSubs.Secondary);
            for (int i = 0; i < count && i < 200; i++)
            {
                string k = "track-list/" + i + "/";
                if (!int.TryParse(get(k + "id"), out int id)) continue;
                string type = get(k + "type");
                // mpv calls the second subtitle "selected" too; Selected stays the main one everywhere in Blend
                bool secondary = type == "sub" && (get(k + "main-selection") == "1" || second == id.ToString(CultureInfo.InvariantCulture));
                list.Add(new MediaTrack
                {
                    Id = id, Type = type, Title = get(k + "title"), Lang = get(k + "lang"), Codec = get(k + "codec"),
                    Selected = !secondary && get(k + "selected") == "yes", Secondary = secondary, External = get(k + "external") == "yes",
                    Default = get(k + "default") == "yes", Forced = get(k + "forced") == "yes",
                    FfIndex = int.TryParse(get(k + "ff-index"), out int ff) ? ff : -1, ExternalFile = get(k + "external-filename"),
                    Width = Int(get(k + "demux-w")), Height = Int(get(k + "demux-h")), Bitrate = Int(get(k + "hls-bitrate")), AlbumArt = get(k + "albumart") == "yes",
                });
            }
            return list;
        }

        static int Int(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

        static double Dbl(IntPtr p) => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p));

        void Post(Action a)
        {
            if (closing) return;
            ui.Post(_ => { if (!closing) Log.Safe(a); }, null);
        }

        public void Load(string path) => Command("loadfile", path, "replace");

        public void Command(params string[] args)
        {
            if (ctx == IntPtr.Zero || closing || args == null || args.Length == 0) return;
            ulong replyId = args[0] == "seek" ? SeekReplyId : 0;
            int r = LibMpv.CommandAsync(ctx, replyId, args);
            if (r < 0) Log.Note("mpv " + string.Join(" ", args) + ": " + LibMpv.Error(r));
        }

        public void Set(string name, string value)
        {
            if (ctx == IntPtr.Zero || closing) return;
            int r = LibMpv.CommandAsync(ctx, 0, new[] { "set", name, value ?? "" });
            if (r < 0) Log.Note("mpv set " + name + "=" + value + ": " + LibMpv.Error(r));
        }

        public string Get(string name) => ctx == IntPtr.Zero || closing ? null : LibMpv.GetProperty(ctx, name);

        public Task<bool> SaveFrameAsync(string path)
        {
            if (ctx == IntPtr.Zero || closing || string.IsNullOrEmpty(path)) return Task.FromResult(false);
            ulong id = FrameReplyBase + (ulong)Interlocked.Increment(ref frameSeq);
            var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            frameWaits[id] = wait;
            // async: mpv encodes on its own worker, playback carries on
            int r = LibMpv.CommandAsync(ctx, id, new[] { "screenshot-to-file", path, "video" });
            if (r < 0 && frameWaits.TryRemove(id, out _)) wait.TrySetResult(false);
            return wait.Task;
        }

        public RawFrame Screenshot(string flags)
        {
            if (ctx == IntPtr.Zero || closing) return null;
            int r = LibMpv.CommandRet(ctx, new[] { "screenshot-raw", flags }, node =>
            {
                var f = new RawFrame
                {
                    Width = (int)MpvNode.Long(node, "w"),
                    Height = (int)MpvNode.Long(node, "h"),
                    Stride = (int)MpvNode.Long(node, "stride"),
                };
                IntPtr d = MpvNode.MapGet(node, "data");
                f.Data = d != IntPtr.Zero ? MpvNode.Value(d) as byte[] : null;
                return f;
            }, out RawFrame frame);
            if (r < 0) { Log.Note("screenshot-raw " + flags + ": " + LibMpv.Error(r)); return null; }
            return frame != null && frame.Width > 0 && frame.Height > 0 && frame.Data != null && frame.Data.Length >= frame.Stride * frame.Height ? frame : null;
        }

        public void Dispose()
        {
            if (ctx == IntPtr.Zero) return;
            closing = true;
            var c = ctx;
            try
            {
                // wake the event thread so it sees closing and leaves mpv_wait_event, then destroy (never both at once)
                LibMpv.mpv_wakeup(c);
                if (events.IsAlive && !events.Join(3000)) Log.Note("mpv event thread didn't stop in time");
                LibMpv.mpv_terminate_destroy(c);
            }
            catch (Exception ex) { Log.Crash(ex); }
            ctx = IntPtr.Zero;
            foreach (var id in frameWaits.Keys)
                if (frameWaits.TryRemove(id, out var wait)) wait.TrySetResult(false);
        }
    }
}
