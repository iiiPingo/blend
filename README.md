<p align="center"><img src="docs/logo.png" width="96" alt="Blend logo"></p>
<h1 align="center">Blend</h1>
<p align="center">A fast, minimal video player for Windows 11 with a built-in editor. Beta.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## New in 1.3.0 BETA
- Added experimental RAM-only torrent streaming (off by default in Settings > Streaming) with a built-in RSS search window (`Ctrl+Shift+O`), episode and downloads badges, group filter, magnet links, and `.torrent` support.
- Added a RAM cache size dropdown in Settings > Streaming (64 MB to 5 GB, default 256 MB) with 64-bit byte handling and fast playback startup.
- Added manual Check for updates and one-click self-updating in Settings > General, with automatic rollback if relaunching fails.
- Fixed `Ctrl+Backspace`, `Ctrl+Delete`, and `Ctrl+A` across all text boxes.

## Features
- Plays local videos with hardware decoding, HDR tone mapping and volume up to 150%. The controls hide while you watch.
- Anime4K upscaling, smooth motion, dialogue boost, skip intro and outro (chapters first, optional AniSkip lookup), Sub or Dub track picking and auto-sync for subtitles.
- Resume where you left off, watched ticks in Up next, HDR-safe seekbar thumbnail preview and stop after this episode.
- Editor in the bar: cut, split, merge and crop with undo, then export, shrink to a target size or copy the clip to the clipboard.
- Pin as a mini-player, configurable zoom steps, hold for 2x speed, copy a frame, remove black bars, Per-Monitor v2 DPI scaling and optional multi-window mode.
- Anime tools: pick the anime for a folder by hand, rename a folder's episodes to an AniSkip-friendly format (with Undo, from Settings or the folder right-click menu), the anime's poster on Discord, and AniList / MAL progress sync.
- Up next queue, customizable seek steps and shortcuts, Windows media keys, optional Discord status, Dark and OLED themes with custom accent colour picker.
- No tray icon and nothing left running.

## Install
Download the zip from [Releases](../../releases/latest), unzip it into its own folder and run `Blend.exe`. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

On first run Blend downloads the player engine and the upscaling shaders into `%APPDATA%\Blend\tools`. It gets ffmpeg the first time a feature needs it, or uses Pour's copy.

## Build
C# WinForms, .NET Framework 4.8, no packages.
```
dotnet build src -c Release
```
Tests: build `tests/DeskRun` and `tests/BlendTests`, then run `DeskRun.exe BlendTests.exe`.

## Third-party
Downloaded on your PC, not bundled: [mpv](https://mpv.io) (libmpv, [Windows builds](https://github.com/shinchiro/mpv-winbuild-cmake)), [FFmpeg](https://ffmpeg.org) ([yt-dlp builds](https://github.com/yt-dlp/FFmpeg-Builds)) and [Anime4K](https://github.com/bloc97/Anime4K), each under its own license. The Lexend font is bundled under the SIL Open Font License (`src/fonts/OFL.txt`).

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`.
