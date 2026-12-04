# Blend

A fast, minimal video player for Windows 11, built on libmpv and ffmpeg. Open a video, watch it, close it. No tray icon and nothing left running.

## What it does
- Plays local videos with hardware decoding and automatic HDR tone mapping, volume up to 150%
- A top bar and floating controls that only show while the mouse moves over the video or rests on them. They fade out after 1 second, paused or not, and at once when the mouse leaves Blend
- Scroll over the video for volume, with a small volume bar of its own
- Skip intro, with optional auto-skip for intros and outros, chapter marks, frame stepping, quick rotate
- Hold the mouse on the video, or a side button, for 2x speed
- Pin as a small always-on-top mini-player that keeps the window's shape
- Zoom into the picture (Ctrl+= / Ctrl+-, or Ctrl and the wheel), back to 100% with Ctrl+0
- Right-click the video for Blend's own menu, with every action's key beside it
- Subtitles: styled .ASS is left as made, plain subtitles can be restyled, sync in 0.1s steps, drag and drop to load
- Auto-sync subtitles (off by default): listens to the first 15 minutes and lines the subtitles up with the speech, with Undo. Also in the Subtitles popup as Auto-sync now. Only the timing moves, never the file
- Audio sync in 50ms steps, Sub, Dub or Custom track picking by language
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Removes baked-in black bars with one click
- Editor in the bar: cut, split and merge with keyframe snapping, reorderable parts, a crop frame over the video, undo and redo, then export, crop/rotate or shrink to a target size (NVENC / QSV / AMF with x264 two-pass fallback), with or without the audio
- Up next queue popup with cached 16:9 thumbnails, episode badges and Auto-play next
- Copies the current frame (upscaled, with or without subtitles) or exported video file to the clipboard
- Shows up in Windows' media controls, so keyboard and headphone media keys work
- Dark and OLED themes with accent colours

## Intro and outro
Blend reads them from chapter names (OP, Opening, Intro, ED, Ending, Outro, Credits, Preview) or from a chapter of about a minute and a half near the start or end. Auto-skip intro and Auto-skip outro are off until you turn them on, and each automatic skip shows a note with Undo. In a file without chapters, Skip intro jumps 85 seconds (you can change that).

## Sub or dub
- Sub: Japanese or original audio, with full subtitles in your language. Signs and songs tracks are passed over, and .ASS wins over .SRT
- Dub: audio in your dub language, with signs and songs subtitles only, otherwise none. A video without that dub plays as Sub and says so
- Custom: your audio and subtitle languages, when a video has them

A track you pick in the player stays for that video.

## Editor
The Editor button swaps the bar's buttons for the editor's: Start, End, Split, Keep or cut, Delete, Crop, Snap KF, Parts, Undo, Redo, Export and Done. The seek bar above shows the kept and cut parts, with handles for Start and End. Parts opens a small list to pick, reorder or delete parts. Crop puts a frame over the video with aspect presets (Free, 16:9, 9:16, 4:3, 1:1, Match black bars) and the size in pixels; after Done the video shows cropped, and the export crops the same area. Every edit can be undone. A finished export or Done goes back to the player, and Blend always opens as the player.

## Settings
General, Bar and controls (which buttons show, chapter marks, hide delay), Playback, Subtitles and Shortcuts. The Skip intro button on the bar is off until you turn it on. Everything is saved in `%APPDATA%\Blend\settings.ini`.

Blend adds itself to Open with and Default apps for your account the first time it runs. Unregister in Settings undoes that and keeps it undone.

## Shortcuts
They work while Blend is focused. There are no global hotkeys. All of them but Esc can be changed in Settings, where you can also set keys for mute, next and previous video, remove black bars and copy with subtitles.

| Key | Does |
| --- | --- |
| Space | Play or pause |
| S | Skip intro |
| Left, Right | Back or forward 5 seconds |
| Shift+Left, Shift+Right, J, L | Back or forward 30 seconds |
| PageDown, Tab / PageUp, Shift+Tab | Next / previous chapter (the skip length from Settings without chapters) |
| . and , | One frame forward or back |
| Up, Down | Volume |
| F or double-click | Fullscreen (Esc leaves) |
| Ctrl+= or Num +, Ctrl+- or Num -, Ctrl+0 or Num 0 | Zoom in, out, back to 100% |
| Q | Up next queue |
| Ctrl+, | Settings |
| Ctrl+C | Copy the upscaled frame |
| Ctrl+O | Open a video |

In the editor:

| Key | Does |
| --- | --- |
| E | Open or close the editor (Esc closes it too) |
| [ / ] | Set start or end of the part |
| X | Split at the playhead |
| K | Keep or cut the part |
| Delete / Backspace | Delete the part |
| Ctrl+Z, Ctrl+Y or Ctrl+Shift+Z | Undo, redo |
| C | Crop (Esc closes the frame) |
| Ctrl+E | Export or shrink |

## First run
Blend downloads the player engine (libmpv) and the Anime4K shaders into `%APPDATA%\Blend\tools` the first time it opens. If Pour is installed, Blend uses Pour's ffmpeg instead of downloading its own.

## Build
`dotnet build src -c Release` (C# WinForms, .NET Framework 4.8, no packages).

Tests: `dotnet build tests/DeskRun -c Release`, `dotnet build tests/BlendTests -c Release`, then run `DeskRun.exe BlendTests.exe` so the checks run on a hidden desktop. Add `render <dir>` for pictures of the UI, or `logo <dir>` for the logo options sheet (also in `logo/`).

## License
Lexend font: SIL Open Font License (`src/fonts/OFL.txt`).
