Blend 1.1.0 (beta)
A fast, minimal video player for Windows 11 with a built-in editor.

Run Blend.exe, then drop a video on it or press Ctrl+O.
The first run downloads the player engine and the upscaling shaders into %APPDATA%\Blend\tools.
ffmpeg is downloaded the first time a feature needs it (if Pour is installed, Blend uses Pour's).
Blend adds itself to Open with and Default apps. Unregister in Settings undoes that.

This is a beta. Things may still break.

NEW IN 1.1.0:
- Fixed seekbar scrubbing and hover thumbnails on heavy 4K HEVC HDR / Dolby Vision files: smooth mouse tracking with single-in-flight keyframe seeks, exact seek on release, silent audio while dragging, HDR tone-mapped PNG thumbnails (or time-only if a frame can't be decoded), and non-blocking async player commands.
- Fixed resume on heavy files (waits for file-loaded and playback-restart before seeking) and added watched ticks in Up next (right-click to mark unwatched).
- Fixed clicking the top bar to drag the window, double-click to maximize/restore, and right-click for the Windows window menu (nothing drags in fullscreen).
- Added a clean "No media" empty screen with a themed Browse button; with no media open, only Ctrl+O and Browse open the file picker, and Space, Shift, Enter and arrow keys do nothing.
- Switched to Per-Monitor v2 DPI awareness so Win+Shift+Left/Right moves Blend smoothly across monitors with different scaling (including staying fullscreen on the other monitor).
- Fixed Remove black bars in fullscreen and on 4:3 videos so baked-in side bars are cropped without zooming over subtitles.
- Improved Auto subtitle sync for anime with background music and Subtitle-styled .ass tracks, and added external subtitle loading from Subs/Subtitles/Sub subfolders or unique episode-number matching.
- Added Zoom step (2%, 5%, 10%, 25%), custom dark accent colour picker with automatic readable text contrast, dark grey-blue default accent matching the logo, and accent-tinted in-app logo and window icon for other accents.
- Added optional AniSkip intro/outro lookup (off by default; chapters stay first) with Skip intro / Skip outro buttons, plus optional Discord status support (off by default, needs Discord app Client ID setup).
- Added Auto-skip intro/outro, Smooth motion, and Stop after this episode in the right-click menu, Dialogue boost in Audio, customizable short/long seek steps, a playback speed cycle shortcut (D for +0.05x up to 5x wrapping to 1x, Shift+D for -0.05x), and optional multi-window mode.

What's in it:
- Hardware decoding, HDR tone mapping, volume up to 150%, Smooth motion, Dialogue boost
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Skip intro, optional auto-skip for intros and outros, each with Undo
- Resume where you left off, watched ticks, Stop after this episode, seekbar thumbnail previews
- Sub, Dub or Custom track picking by language
- Subtitle styling, sync in 0.1s steps, subfolder/episode auto-load, and optional auto-sync (off by default)
- Editor: cut, split, merge, reorder, crop, rotate, undo and redo, export or shrink, with or without audio
- Up next queue, mini-player, zoom, copy a frame, remove black bars, optional multi-window mode
- Dark and OLED themes with accent colours

Keys (change them in Settings > Shortcuts):
Space play or pause, S skip intro, Left/Right short seek (default 5 seconds, 1 to 60s in Settings),
Shift+Left/Right or J/L long seek (default 30 seconds, 5 to 300s in Settings),
PageUp/PageDown chapters, , and . one frame, Up/Down volume, F fullscreen,
Ctrl+= / Ctrl+- / Ctrl+0 zoom, Q queue, Ctrl+, settings, Ctrl+C copy frame, E editor.
In the editor: [ and ] start and end, X split, K keep or cut, Delete, C crop,
Ctrl+Z and Ctrl+Y undo and redo, Ctrl+E export.

Intro and outro are read from chapter names (OP, Intro, ED, Outro, Credits, Preview) or a chapter
of about a minute and a half near the start or end. Without chapters, Skip intro jumps 85 seconds.

Settings are in %APPDATA%\Blend\settings.ini and resume history is in %APPDATA%\Blend\resume.ini. Both are kept when you update.
FONT-LICENSE.txt is the license for the bundled font.
