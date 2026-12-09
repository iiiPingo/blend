using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Blend
{
    // records what features ask of the player; never touches libmpv
    sealed class FakePlayer : IPlayer
    {
        public PlayState State { get; } = new PlayState();
        public event Action StateChanged, FileLoaded, PlaybackRestart, SeekCompleted, EndOfFile;
        public event Action<string> FileFailed;
        public readonly List<string> Log = new List<string>();
        public readonly Dictionary<string, string> Props = new Dictionary<string, string>();
        public RawFrame Frame;
        public string LastScreenshotMode;
        public string SubsAtScreenshot;
        public bool AutoPlaybackRestart = true;
        public Func<string, string> FailLoad;

        public void Load(string path)
        {
            Log.Add("load " + path);
            string err = FailLoad?.Invoke(path);
            if (err != null)
            {
                State.Path = null;
                State.Idle = true;
                StateChanged?.Invoke();
                FileFailed?.Invoke(err);
                return;
            }
            if (DeferLoad) { deferredPath = path; return; }
            State.Path = path;
            State.Idle = false;
            FileLoaded?.Invoke();
            if (AutoPlaybackRestart) PlaybackRestart?.Invoke();
        }

        // DeferLoad: Load only records the request, as while mpv is still buffering; State.Path keeps the old value until CompleteLoad
        public bool DeferLoad;
        string deferredPath;
        public string DeferredPath => deferredPath;
        public void CompleteLoad()
        {
            string p = deferredPath;
            deferredPath = null;
            if (p == null) return;
            State.Path = p;
            State.Idle = false;
            FileLoaded?.Invoke();
            if (AutoPlaybackRestart) PlaybackRestart?.Invoke();
        }
        public void RaiseFileLoaded() => FileLoaded?.Invoke();
        public void Command(params string[] args)
        {
            Log.Add(string.Join(" ", args));
            // change-list <option> append <item>: one entry added to a list option as it is, entries kept apart by a newline here
            if (args.Length == 4 && args[0] == "change-list" && args[2] == "append")
                Props[args[1]] = Props.TryGetValue(args[1], out var cur) && cur.Length > 0 ? cur + "\n" + args[3] : args[3];
        }
        public void Set(string name, string value) { Props[name] = value; Log.Add("set " + name + "=" + value); }
        // mpv reads "sid" back as a track number or "no", never "auto" (that is only what it was asked to do)
        public string Get(string name) => Props.TryGetValue(name, out var v) ? (name == "sid" && v == "auto" ? "no" : v) : null;
        public Action OnRefresh;            // tests fill in what a freshly loaded file holds
        public void Refresh() => OnRefresh?.Invoke();
        public RawFrame Screenshot(string flags) { LastScreenshotMode = flags; SubsAtScreenshot = Get("sub-visibility"); return Frame; }
        public Func<string, bool> OnSaveFrame;      // tests write the "frame" file; null means no picture
        public readonly List<string> SavedFrames = new List<string>();
        public Task<bool> SaveFrameAsync(string path) { SavedFrames.Add(path); return Task.FromResult(OnSaveFrame?.Invoke(path) ?? false); }
        public void Raise() { StateChanged?.Invoke(); EndOfFile?.Invoke(); }
        public void RaiseState() => StateChanged?.Invoke();
        public void RaisePlaybackRestart() { PlaybackRestart?.Invoke(); SeekCompleted?.Invoke(); }
        public void RaiseSeekCompleted() { SeekCompleted?.Invoke(); }
        public void RaiseFileFailed(string reason) { FileFailed?.Invoke(reason); }
        public void Dispose() { }
    }
}
