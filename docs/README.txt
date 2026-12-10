Blend 1.8.0 BETA
A fast, minimal video player for Windows 11 with a built-in editor.

Run Blend.exe, then drop a video on it or press Ctrl+O.
The first run downloads the player engine and the upscaling shaders into %APPDATA%\Blend\tools.
ffmpeg is downloaded the first time a feature needs it (if Pour is installed, Blend uses Pour's).
Blend adds itself to Open with and Default apps. Unregister in Settings undoes that.

This is a beta. Things may still break.

NEW IN 1.8.0:
- Pick episodes from a season pack, then play them or download them one at a time into one folder
- Right-click a downloaded or playing video for Open file location and Copy file, then paste it into Discord or Explorer
- Streams can load online subtitles by themselves, and subtitle sync works on streams (turn it on in Settings > Subtitles)
- My List: right-click a show to Search in Sources
- Movies & Series downloads get clean names, with series filed under the show's folder
- Encrypted DNS is now off by default. Turn it on in Settings > Streaming
- Fixed: the Sections popup closing when you moved the mouse
- Fixed: recently opened files showing on the taskbar menu

NEW IN 1.7.0:
- Torrent batches in Up next: every episode of a whole-series torrent is listed and plays on. With TorBox or Real-Debrid only the episode you play gets a link.
- Up next continues into the next season's folder (for example PART2). Repeat all keeps looping the current folder.
- Title language in Settings > Anime & Tracking: English (default) or Romaji.
- Make season folders in Settings > Anime & Tracking: one folder per airing show on your AniList or MAL Watching list.
- Mouse buttons 4 and 5 can be bound in Settings > Shortcuts. Unbound, holding one still gives 2x speed.
- Sources tab in the stream window: import .json source files, then search, browse and play. No sources are included. Needs the Microsoft Edge WebView2 runtime that comes with Windows 11, so keep the DLLs next to Blend.exe.

- Built-in Encrypted DNS (DoH) in Settings > Streaming, on by default (Cloudflare, Google, Quad9 or System default), so you never need to change Windows DNS settings.
- The Sources tab looks like My List and shows your watched / total progress on cards. A source can set browseUrl for a default grid.

NEW IN 1.5.0:
- Online subtitle browser (SubSource, SubDL, and OpenSubtitles v3) with Season/Episode filtering and an L shortcut in the Subtitles menu.
- Spacebar quick-resume and a Recently played strip on the home screen, with non-black thumbnails and toggles in Settings.
- My List tab in the stream window: browse your AniList and MyAnimeList Watching, Plan to Watch, and Completed lists with posters, and click any show to search your configured feeds.
- Download manager and live Downloads library tab: queue background downloads with speed, ETA, cancel, retry, and a clickable progress pill in the top bar.
- Linked library folders in Settings > Streaming: add extra folders (such as OneDrive or another drive) to browse alongside your Downloads folder, with OneDrive Files On-Demand safety so cloud-only files are not hydrated during scans.
- Multiple named RSS search feeds in Settings > Streaming, plus a toggle to hide anime from Movies & Series results, and optional TorBox and Real-Debrid API key support.
- Non-blocking MyAnimeList start status prompt when starting an anime not yet marked as Watching (asked once per session).
- Crisp Arabic text rendering with bundled Noto Sans Arabic, plus multi-step Undo/Redo in text boxes.
- Fixed episode renamer file locks, auto-play next episode at end of file, and Settings input box sync when scrolling.

NEW IN 1.4.2:
- Extra trackers box in Settings > Streaming: add your own tracker addresses to search result magnets (blank by default).

NEW IN 1.4.1:
- Recently opened list in each tab of the stream window.
- Rename button in Up next, with Undo.
- Smooth UI switch in Settings > General.
- Optional daily update check (off until you turn it on) and a What's new window.
- Up next shows pictures for streams and finished downloads.
- Blend no longer comes with a search source. Paste your own RSS feed URL with {query} in the stream window or in Settings > Streaming. A URL you already saved is kept.
- Up next refills after a stream, after reopening a video and when you drop files.
- Moving to the next streamed episode no longer saves the old position under the new one.

NEW IN 1.4.0:
- Visual polish and smooth eased motion across the player, bars, popups, and settings, with zero timer activity at rest during playback and full support for Windows Animation effects.
- Added subtle surface depth derived from your accent colour: soft accent gradients, 1px top inner highlights on cards and pills, rounded floating surfaces with drop shadows, and fading accent focus rings on text boxes and search bars.
- Upgraded the seekbar and volume slider so the track and glowing knob grow smoothly on hover with zero added scrubbing lag, plus sliding toggle knobs, sliding tab and section indicators, and smooth list hover highlights.
- Popups, menus and the Up next list now glide: one soft highlight slides between rows, popups rise in with a smoked glass look and a feathered shadow, and scroll bars are slim overlays that appear when you scroll and fade away at rest.
- Settings and the stream window slide and fade between pages and tabs, cards lift gently under the mouse, and colour swatches grow smoothly when you point at them.
- Export, anime picker and tracker windows now use the same buttons, cards and inputs as the rest of Blend.

NEW IN 1.3.0:
- Added a Movies & Series tab to the stream window that works with Stremio add-ons you add yourself, with search by Cinemeta.
- Added Download & Stream: save a copy to a folder you choose while it plays, with progress in the top bar.
- Added experimental RAM-only torrent streaming (off by default in Settings > Streaming) with a built-in RSS search window (Ctrl+Shift+O), episode and downloads badges, group filter, magnet links, and .torrent support. Cache stays in RAM and is freed immediately when you close the video.
- Added a RAM cache size dropdown in Settings > Streaming (64 MB to 5 GB, default 256 MB) with 64-bit byte math, instant startup on large caches, and live apply.
- Added manual Check for updates and one-click self-updating in Settings > General, with automatic rollback if relaunching fails.
- Fixed Ctrl+Backspace, Ctrl+Delete, and Ctrl+A across all text boxes in Blend.

NEW IN 1.2.0:
- Added a "Show progress bar in screen share" toggle in Settings > General (off by default) that keeps the playback bar docked inside Blend's window so Discord and OBS window capture pick it up cleanly.
- Reorganized Settings into 6 sections (General, Playback, Video & Audio, Discord, Anime & Tracking, Shortcuts) with live search (Ctrl+F).
- Added a Cast screen button (Win+K) to the top bar, plus a "Keep window in place when pinning" toggle in Settings > General (on by default).
- Compacted the right-click menu with Video, Zoom, Seek, and Auto-skip submenus and shorter shortcut labels.
- Added an OSD timer option (1s to 5s) in Settings > Playback for on-screen toasts and the volume HUD.
- Added Anime & Tracking tools: identify an anime folder by hand, bulk-rename episodes for AniSkip with Undo (from Settings or the folder right-click menu), optional Discord poster art and episode titles, and optional AniList / MyAnimeList progress sync.
- Added taskbar preview media buttons (Previous, Play/Pause, Next) with a toggle in Settings > General.
- Replaced native dialogs with custom dark rounded controls across Settings, Anime Picker, Discord setup, and tracker sign-in, kept Discord online lookups strictly opt-in, and fixed subtitle matching on .5 episode files.

NEW IN 1.1.1:
- Added Copy clip in the export window: pick 10 MB (default), 25 MB, 50 MB, 100 MB, 500 MB or Original, and the edited clip lands on the clipboard as an .mp4 you can paste with Ctrl+V into a chat or a folder. With a size limit it is encoded as H.264 and AAC to land under that size, at a smaller resolution when needed; a clip too long for the size gets a message instead of a broken file. Original has no limit. Clips are kept in %TEMP%\Blend\clips and old ones are cleared out.
- Added a second subtitle (Subtitles > Secondary subtitle), shown at the top while the main one stays at the bottom.
- Added a subtitle offset remembered per folder: Apply offset to this folder, and Clear folder offset.
- Added Reset speed (Ctrl+D).
- Added Picture sliders in Settings > Playback: brightness, contrast, saturation, gamma and hue. Double-click a slider to reset it.
- Moved the editor button from the bottom bar to an Edit video button beside Settings in the top bar. It opens and closes the editor, the same as E; Ctrl+E in the editor opens the export window.
- The Up next popup now stays open while you use it, and closes with a click outside, Esc, or its button.
- Redrew the Shuffle and Repeat icons.
- Fixed Save in the editor refusing a good lossless cut: such a cut starts on the keyframe just before your start point, so it runs a few seconds longer.
- Discord status now works without setting up your own Application ID, and shows Blend's logo.

NEW IN 1.1.0:
- Fixed seekbar scrubbing and hover thumbnails on heavy 4K HEVC HDR and Dolby Vision files: smooth mouse tracking with single-in-flight keyframe seeks, exact seek on release, silent audio while dragging, HDR tone-mapped PNG thumbnails (fixed Dolby Vision Profile 5 Vulkan/libplacebo args with safe fallback), automatic ffmpeg download when needed for thumbnails, and non-blocking async player commands.
- Fixed resume on heavy files (waits for file-loaded and playback-restart before seeking) and added watched ticks in Up next (right-click to mark unwatched).
- Upgraded the Up next queue with watch order sorting, shuffle (Shift+S), repeat modes (R: Off, Repeat all, Repeat one), a Clear button, fixed text clipping/layout, and safe recovery when a file fails to load or was moved.
- Added an in-place Save button in the editor's Export window that safely replaces the original file after verifying the output, then reopens at the adjusted spot.
- Added Lock window to video shape (on by default; hold Shift to resize freely, smoothly adapts when switching videos, rotating, or removing black bars).
- Added Close video (Ctrl+W, rebindable) plus Open a video and Close video in both the right-click menu and More menu, returning cleanly to the centered "No media" screen while keeping Esc non-destructive.
- Fixed clicking the top bar to drag the window, double-click to maximize/restore, and right-click for the Windows window menu (nothing drags in fullscreen).
- Switched to Per-Monitor v2 DPI awareness across the main window, Settings, Color Picker, and Export dialogs so moving Blend between monitors with different scaling stays sharp and aligned.
- Fixed Remove black bars in fullscreen and on 4:3 videos, and cancelled in-flight black-bar ffmpeg scans immediately on file switch or window close.
- Improved Auto subtitle sync for anime with background music and Subtitle-styled .ass tracks, and added external subtitle loading from Subs/Subtitles/Sub subfolders or unique episode-number matching.
- Added Zoom step (2%, 5%, 10%, 25%), custom dark accent colour picker with automatic readable text contrast, dark grey-blue default accent matching the logo, and accent-tinted in-app logo and window icon for other accents (fixed multi-window icon disposal).
- Added optional AniSkip intro/outro lookup (AniList primary with Jikan fallback, better filename/season matching, partial-chapter merging, seekbar markers), guarded cold-open "Intro" chapters from false auto-skips, and updated menu labels to show Skip intro / Skip outro dynamically.
- Added optional Discord status support (off by default) with a built-in setup dialog to save your Discord Application ID in settings.ini and enable it right away.
- Added Auto-skip intro/outro, Smooth motion, and Stop after this episode in the right-click menu, Dialogue boost in Audio, customizable short/long seek steps, a playback speed cycle shortcut (D / Shift+D), optional multi-window mode, and cleaner resource cleanup on exit.

What's in it:
- Hardware decoding, HDR tone mapping, volume up to 150%, Smooth motion, Dialogue boost
- Anime4K upscaling (Off, Fast, Balanced, HQ) with Hold to compare
- Skip intro, optional auto-skip for intros and outros, each with Undo
- Resume where you left off, watched ticks, Stop after this episode, seekbar thumbnail previews
- Sub, Dub or Custom track picking by language
- Subtitle styling, sync in 0.1s steps, subfolder/episode auto-load, and optional auto-sync (off by default)
- Editor: cut, split, merge, reorder, crop, rotate, undo and redo, export or shrink, with or without audio
- Copy clip: the edited clip as an .mp4 on the clipboard, with a size limit if you want one
- Up next queue, mini-player, zoom, copy a frame, remove black bars, optional multi-window mode
- Dark and OLED themes with accent colours

Keys (change them in Settings > Shortcuts):
Space play or pause, S skip intro, Left/Right short seek (default 5 seconds, 1 to 60s in Settings),
Shift+Left/Right or J/L long seek (default 30 seconds, 5 to 300s in Settings),
PageUp/PageDown chapters, , and . one frame, Up/Down volume, F fullscreen,
D faster, Shift+D slower, Ctrl+D back to 1x, Ctrl+= / Ctrl+- / Ctrl+0 zoom, Q queue, Shift+S shuffle, R repeat, Ctrl+W close video, Ctrl+, settings, Ctrl+C copy frame, E editor.
In the editor: [ and ] start and end, X split, K keep or cut, Delete, C crop,
Ctrl+Z and Ctrl+Y undo and redo, Ctrl+E export.

Intro and outro are read from chapter names (OP, Intro, ED, Outro, Credits, Preview) or a chapter
of about a minute and a half near the start or end. Without chapters, Skip intro jumps 85 seconds.

Settings are in %APPDATA%\Blend\settings.ini and resume history is in %APPDATA%\Blend\resume.ini. Both are kept when you update.
FONT-LICENSE.txt is the license for the bundled font.
