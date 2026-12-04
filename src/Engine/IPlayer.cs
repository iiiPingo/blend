using System;
using System.Collections.Generic;

namespace Blend
{
    // What the rest of Blend sees of the player. MpvPlayer is the real one; tests use a fake.
    interface IPlayer : IDisposable
    {
        PlayState State { get; }
        event Action StateChanged;          // on the UI thread, coalesced
        event Action FileLoaded;            // on the UI thread
        event Action EndOfFile;             // on the UI thread (natural end, not a stop)

        void Load(string path);
        void Command(params string[] args);
        void Set(string name, string value);
        string Get(string name);
        // raw frame from screenshot-raw (flags: video | subtitles | window); null if there is no picture
        RawFrame Screenshot(string flags);
    }

    sealed class PlayState
    {
        public string Path, Title;
        public bool Paused = true, Idle = true, Eof, Muted;
        public double Position, Duration, Volume = 100;
        public int VideoW, VideoH;
        public readonly List<double> Chapters = new List<double>();
        public bool HasFile => !Idle && !string.IsNullOrEmpty(Path);
        public bool Playing => HasFile && !Paused && !Eof;
    }

    // one frame as mpv hands it over: bgr0, top-down
    sealed class RawFrame
    {
        public int Width, Height, Stride;
        public byte[] Data;
    }
}
