# Blend

A fast, minimal video player for Windows 11, built on libmpv and ffmpeg. Open a video, watch it, close it. No tray icon, nothing left running, no config files.

## What it does
- Plays local videos with hardware decoding and automatic HDR tone mapping, volume up to 150%
- Shows up in Windows' media controls, so keyboard and headphone media keys work
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Removes baked-in black bars with one click
- Copies the current frame (upscaled, no subtitles) to the clipboard
- Dark and OLED themes

## First run
Blend downloads the player engine (libmpv) and the Anime4K shaders into `%APPDATA%\Blend\tools` the first time it opens. If Pour is installed, Blend uses Pour's ffmpeg instead of downloading its own.

## Build
`dotnet build src -c Release` (C# WinForms, .NET Framework 4.8, no packages).

Tests: `dotnet build tests/DeskRun -c Release`, `dotnet build tests/BlendTests -c Release`, then run `DeskRun.exe BlendTests.exe` so the checks run on a hidden desktop.

## License
Lexend font: SIL Open Font License (`src/fonts/OFL.txt`).
