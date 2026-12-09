<p align="center"><img src="docs/logo.png" width="96" alt="Blend logo"></p>
<h1 align="center">Blend</h1>
<p align="center">A fast, minimal video player for Windows 11 with a built-in editor. Beta.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## New in 1.7.0
- Torrent batches in Up next: every episode of a whole-series torrent is listed and plays on, and Up next continues into the next season's folder.
- Title language (English or Romaji) and a Make season folders tool for your AniList or MAL Watching list, in Settings > Anime & Tracking.
- Mouse buttons 4 and 5 can be bound in Settings > Shortcuts.
- Sources tab in the stream window: import `.json` source files to search, browse and play. It looks like My List and shows your progress on cards. No sources are included.
- Built-in Encrypted DNS (DoH), on by default, in Settings > Streaming.

## New in 1.6.0
- Saved originals vault: optionally keep the uncut original when saving edits, with a storage limit (5 GB, 10 GB, 25 GB, or Unlimited), one-click Revert to original, and Edit original again with your saved handles restored.
- Multi-layer editor audio: open the Audio drawer to view waveforms, draw smooth volume curves, mute/solo tracks, adjust per-section volume, and add external audio files (.mp3, .wav, .m4a, .flac).
- Live audio enhancement: Dialogue boost (Light, Medium, Strong), Night mode loudness normalizer, 6-band equalizer with presets, Stereo/Mono output, and Left/Right balance in Settings and the Audio menu.
- Timeline section drag-to-reorder and Sections dropdown, optional Anime4K quick button on the player bar, session zoom memory, and Windows taskbar playback progress.

## Features
- Plays local videos with hardware decoding, HDR tone mapping and volume up to 150%. The controls hide while you watch.
- Anime4K upscaling, smooth motion, dialogue boost, skip intro and outro (chapters first, optional AniSkip lookup), Sub or Dub track picking and auto-sync for subtitles.
- Resume where you left off, watched ticks in Up next, HDR-safe seekbar thumbnail preview and stop after this episode.
- Editor in the bar: cut, split, merge and crop with undo, then export, shrink to a target size or copy the clip to the clipboard.
- Pin as a mini-player, configurable zoom steps, hold for 2x speed, copy a frame, remove black bars, Per-Monitor v2 DPI scaling and optional multi-window mode.
- Anime tools: pick the anime for a folder by hand, rename a folder's episodes to an AniSkip-friendly format (with Undo, from Settings or the folder right-click menu), the anime's poster on Discord, and AniList / MAL progress sync.
- Up next queue, customizable seek steps and shortcuts, Windows media keys, optional Discord status, Dark and OLED themes with custom accent colour picker.
- Experimental torrent streaming (magnet links and .torrent files, held in RAM), off unless you turn it on.
- No tray icon and nothing left running.

## Install
Download the zip from [Releases](../../releases/latest), unzip it into its own folder and run `Blend.exe`. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

On first run Blend downloads the player engine and the upscaling shaders into `%APPDATA%\Blend\tools`. It gets ffmpeg the first time a feature needs it, or uses Pour's copy.

## Build
C# WinForms, .NET Framework 4.8. One NuGet package, Microsoft.Web.WebView2, for the Sources tab.
```
dotnet build src -c Release
```
Tests: build `tests/DeskRun` and `tests/BlendTests`, then run `DeskRun.exe BlendTests.exe`.

## Third-party
Downloaded on your PC, not bundled: [mpv](https://mpv.io) (libmpv, [Windows builds](https://github.com/shinchiro/mpv-winbuild-cmake)), [TorrServer](https://github.com/YouROK/TorrServer) (only if you turn streaming on), [FFmpeg](https://ffmpeg.org) ([yt-dlp builds](https://github.com/yt-dlp/FFmpeg-Builds)) and [Anime4K](https://github.com/bloc97/Anime4K), each under its own license. The Lexend and Noto Sans Arabic fonts are bundled under the SIL Open Font License (`FONT-LICENSE.txt`).

Blend can use AniList, MyAnimeList (through Jikan), AniSkip, SubSource, SubDL, Stremio add-ons, Real-Debrid, TorBox and Discord when you turn those features on, and is not affiliated with or endorsed by any of them. Pictures served from image.tmdb.org belong to TMDB and its contributors; Blend is not endorsed or certified by TMDB.

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`. Third-party notices are in `NOTICE`.
