Blend 1.0.0 (beta)
A fast, minimal video player for Windows 11 with a built-in editor.

Run Blend.exe, then drop a video on it or press Ctrl+O.
The first run downloads the player engine and the upscaling shaders into %APPDATA%\Blend\tools.
ffmpeg is downloaded the first time a feature needs it (if Pour is installed, Blend uses Pour's).
Blend adds itself to Open with and Default apps. Unregister in Settings undoes that.

This is a beta. Things may still break.

What's in it:
- Hardware decoding, HDR tone mapping, volume up to 150%
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Skip intro, optional auto-skip for intros and outros, each with Undo
- Sub, Dub or Custom track picking by language
- Subtitle styling, sync in 0.1s steps, and optional auto-sync (off by default)
- Editor: cut, split, merge, reorder, crop, rotate, undo and redo, export or shrink, with or without audio
- Up next queue, mini-player, zoom, copy a frame, remove black bars
- Dark and OLED themes with accent colours

Keys (change them in Settings > Shortcuts):
Space play or pause, S skip intro, Left/Right 5 seconds, Shift+Left/Right or J/L 30 seconds,
PageUp/PageDown chapters, , and . one frame, Up/Down volume, F fullscreen,
Ctrl+= / Ctrl+- / Ctrl+0 zoom, Q queue, Ctrl+, settings, Ctrl+C copy frame, E editor.
In the editor: [ and ] start and end, X split, K keep or cut, Delete, C crop,
Ctrl+Z and Ctrl+Y undo and redo, Ctrl+E export.

Intro and outro are read from chapter names (OP, Intro, ED, Outro, Credits, Preview) or a chapter
of about a minute and a half near the start or end. Without chapters, Skip intro jumps 85 seconds.

Settings are in %APPDATA%\Blend\settings.ini and are kept when you update.
FONT-LICENSE.txt is the license for the bundled font.
