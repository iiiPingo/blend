using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Blend
{
    // What the rest of Blend sees of the player. MpvPlayer is the real one; tests use a fake.
    interface IPlayer : IDisposable
    {
        PlayState State { get; }
        event Action StateChanged;          // on the UI thread, coalesced
        event Action FileLoaded;            // on the UI thread
        event Action PlaybackRestart;       // on the UI thread (file ready / seek completed)
        event Action SeekCompleted;         // on the UI thread (seek finished or failed)
        event Action EndOfFile;             // on the UI thread (natural end, not a stop)
        event Action<string> FileFailed;    // on the UI thread (loadfile failed with reason)

        void Load(string path);
        void Command(params string[] args);
        void Set(string name, string value);
        string Get(string name);
        // read position, length, chapters and tracks into State right now (a new file's updates may still be on the way)
        void Refresh();
        // raw frame from screenshot-raw (flags: video | subtitles | window); null if there is no picture
        RawFrame Screenshot(string flags);
        // write the frame on screen (video only) to an image file without blocking or seeking; the extension picks the format
        Task<bool> SaveFrameAsync(string path);
    }

    static class PlayerSubs
    {
        // mpv's secondary-sid: the id of the second subtitle track (shown at the top), "no" when there is none
        public const string Secondary = "secondary-sid";
        public static string SecondarySid(this IPlayer p) => p?.Get(Secondary) is string v && v.Length > 0 ? v : "no";
    }

    sealed class PlayState
    {
        public string Path, Title;
        public bool Paused = true, Idle = true, Eof, Muted, Seeking;
        public double Position, Duration, Volume = 100, Speed = 1;
        public int VideoW, VideoH;
        public readonly List<double> Chapters = new List<double>();
        public readonly List<string> ChapterTitles = new List<string>();     // beside Chapters; null where one has no name
        public readonly List<MediaTrack> Tracks = new List<MediaTrack>();
        public bool HasFile => !Idle && !string.IsNullOrEmpty(Path);
        public bool Playing => HasFile && !Paused && !Eof;
    }

    // one entry of mpv's track-list
    sealed class MediaTrack
    {
        public int Id;
        public string Type, Title, Lang, Codec;     // Type: video | audio | sub
        public bool Selected, External, Default, Forced;    // Selected: playing; for subtitles, the main one
        public bool Secondary;                      // subtitles: shown as the second one (mpv's secondary-sid)
        public int Width, Height, Bitrate;          // video: the picture size (mpv's demux-w, demux-h) and, for an HLS variant, its bitrate in bits per second
        public bool AlbumArt;                       // video: a cover picture inside an audio file, not a picture of moving video
        public int FfIndex = -1;                    // the stream's index in the file, for ffmpeg's -map 0:N
        public string ExternalFile;                 // a loaded subtitle or audio file
        public bool IsAss => Codec != null && (Codec.Equals("ass", System.StringComparison.OrdinalIgnoreCase) || Codec.Equals("ssa", System.StringComparison.OrdinalIgnoreCase));
    }

    // one frame as mpv hands it over: bgr0, top-down
    sealed class RawFrame
    {
        public int Width, Height, Stride;
        public byte[] Data;
    }
}
