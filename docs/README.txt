Blend 1.1.0 (beta)
A fast, minimal video player for Windows 11 with a built-in editor.

Run Blend.exe, then drop a video on it or press Ctrl+O.
The first run downloads the player engine and the upscaling shaders into %APPDATA%\Blend\tools.
ffmpeg is downloaded the first time a feature needs it (if Pour is installed, Blend uses Pour's).
Blend adds itself to Open with and Default apps. Unregister in Settings undoes that.

This is a beta. Things may still break.

NEW IN 1.1.0:
- Fixed seekbar scrubbing while paused: the slider and clock follow your mouse cleanly, audio stays silent while dragging, and releasing lands on the exact frame.
- Fixed Remove black bars in fullscreen and on 4:3 videos so baked-in side bars are cropped without zooming over subtitles.
- Improved Auto subtitle sync for anime with background music and Subtitle-styled .ass tracks.
- External subtitles now also load from Subs, Subtitles and Sub subfolders, or match uniquely by episode number.
- Added Resume where you left off (saved in resume.ini) with a Start over button, plus watched ticks in Up next (right-click to mark unwatched).
- Added Auto-skip intro, Auto-skip outro and Stop after this episode to the right-click menu.
- Added Smooth motion in Settings and Dialogue boost in the Audio menu.
- Added customizable short/long seek steps, an Open each video in its own window toggle, and seekbar thumbnail previews.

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
