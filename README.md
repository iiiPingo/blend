<p align="center"><img src="docs/logo.png" width="96" alt="Blend logo"></p>
<h1 align="center">Blend</h1>
<p align="center">A fast, minimal video player for Windows 11 with a built-in editor. Beta.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## Features
- Plays local videos with hardware decoding, HDR tone mapping and volume up to 150%. The controls hide while you watch.
- Anime4K upscaling, skip intro and outro, Sub or Dub track picking and auto-sync for subtitles.
- Editor in the bar: cut, split, merge and crop with undo, then export or shrink to a target size.
- Pin as a mini-player, zoom, hold for 2x speed, copy a frame and remove black bars.
- Up next queue, rebindable shortcuts, Windows media keys, Dark and OLED themes.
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
