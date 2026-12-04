using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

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
        public PlayState State { get; } = new PlayState();
        public event Action StateChanged, FileLoaded, EndOfFile;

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
            { "sub-auto", "fuzzy" },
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

        enum Prop : ulong { Pause = 1, Position, Duration, Title, Path, Volume, Mute, Eof, Idle, DW, DH, Chapters }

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
            LibMpv.Observe(ctx, (ulong)Prop.Chapters, "chapter-list/count", LibMpv.FmtInt64);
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
                    else if (id == LibMpv.EvFileLoaded) Post(() => FileLoaded?.Invoke());
                    else if (id == LibMpv.EvEndFile)
                    {
                        // mpv_event_end_file: int reason (0 = eof)
                        IntPtr data = Marshal.ReadIntPtr(ev, 16);
                        if (data != IntPtr.Zero && Marshal.ReadInt32(data) == 0) Post(() => EndOfFile?.Invoke());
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
                    case Prop.Eof: s.Eof = has && Marshal.ReadInt32(v) != 0; break;
                    case Prop.Idle: s.Idle = has && Marshal.ReadInt32(v) != 0; break;
                    case Prop.DW: s.VideoW = has ? (int)Marshal.ReadInt64(v) : 0; break;
                    case Prop.DH: s.VideoH = has ? (int)Marshal.ReadInt64(v) : 0; break;
                    case Prop.Chapters:
                        s.Chapters.Clear();
                        long n = has ? Marshal.ReadInt64(v) : 0;
                        for (int i = 0; i < n && i < 500; i++)
                            if (double.TryParse(LibMpv.GetProperty(ctx, "chapter-list/" + i + "/time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double t)) s.Chapters.Add(t);
                        break;
                }
            // one post at a time: the UI reads the newest state when it runs
            if (Interlocked.Exchange(ref statePosted, 1) == 0)
                Post(() => { Interlocked.Exchange(ref statePosted, 0); StateChanged?.Invoke(); });
        }

        static double Dbl(IntPtr p) => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p));

        void Post(Action a)
        {
            if (closing) return;
            ui.Post(_ => { if (!closing) Log.Safe(a); }, null);
        }

        public void Load(string path) => Command("loadfile", path, "replace");

        public void Command(params string[] args)
        {
            if (ctx == IntPtr.Zero || closing) return;
            int r = LibMpv.Command(ctx, args);
            if (r < 0) Log.Note("mpv " + string.Join(" ", args) + ": " + LibMpv.Error(r));
        }

        public void Set(string name, string value)
        {
            if (ctx == IntPtr.Zero || closing) return;
            int r = LibMpv.SetProperty(ctx, name, value ?? "");
            if (r < 0) Log.Note("mpv set " + name + "=" + value + ": " + LibMpv.Error(r));
        }

        public string Get(string name) => ctx == IntPtr.Zero || closing ? null : LibMpv.GetProperty(ctx, name);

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
        }
    }
}
