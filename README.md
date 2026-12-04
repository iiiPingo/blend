# Blend

A fast, minimal video player for Windows 11, built on libmpv and ffmpeg. Open a video, watch it, close it. No tray icon, nothing left running, no config files.

## What it does
- Plays local videos with hardware decoding and automatic HDR tone mapping, volume up to 150%
- A top bar and floating controls that get out of the way while you watch
- Skip intro (next chapter, or 85 seconds), chapter marks, frame stepping, quick rotate
- Hold the mouse on the video, or a side button, for 2x speed
- Pin as a small always-on-top mini-player
- Subtitles: styled .ASS is left as made, plain subtitles can be restyled, sync in 0.1s steps, drag and drop to load
- Audio sync in 50ms steps, preferred audio and subtitle languages
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Removes baked-in black bars with one click
- Copies the current frame (upscaled, with or without subtitles) to the clipboard
- Shows up in Windows' media controls, so keyboard and headphone media keys work
- Dark and OLED themes with accent colours

## Shortcuts
They work while Blend is focused. There are no global hotkeys.

| Key | Does |
| --- | --- |
| Space | Play or pause |
| Left, Right | Back or forward 5 seconds |
| Shift+Left, Shift+Right, J, L | Back or forward 30 seconds |
| PageDown, Tab / PageUp | Next / previous chapter (85 seconds without chapters) |
| . and , | One frame forward or back |
| Up, Down | Volume |
| F or double-click | Fullscreen (Esc leaves) |
| Ctrl+C | Copy the upscaled frame |
| Ctrl+O | Open a video |

## First run
Blend downloads the player engine (libmpv) and the Anime4K shaders into `%APPDATA%\Blend\tools` the first time it opens. If Pour is installed, Blend uses Pour's ffmpeg instead of downloading its own.

## Build
`dotnet build src -c Release` (C# WinForms, .NET Framework 4.8, no packages).

Tests: `dotnet build tests/DeskRun -c Release`, `dotnet build tests/BlendTests -c Release`, then run `DeskRun.exe BlendTests.exe` so the checks run on a hidden desktop. Add `render <dir>` for pictures of the UI, or `logo <dir>` for the logo options sheet (also in `logo/`).

## License
Lexend font: SIL Open Font License (`src/fonts/OFL.txt`).
