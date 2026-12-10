# Changelog

All notable changes to Blend. Newest entries go at the top.

## 1.8.0 - 2026-12-10

### Added

- Pick episodes from a season pack, then play them or download them one at a time into one folder
- Right-click a downloaded or playing video for Open file location and Copy file, then paste it into Discord or Explorer
- Streams can load online subtitles by themselves, and subtitle sync works on streams (turn it on in Settings > Subtitles)
- My List: right-click a show to Search in Sources
- Movies & Series downloads get clean names, with series filed under the show's folder

### Changed

- Encrypted DNS is now off by default. Turn it on in Settings > Streaming

### Fixed

- The Sections popup closing when you moved the mouse
- Recently opened files showing on the taskbar menu

## 1.7.0 - update, 2026-12-09

Changes made by ISdook

### Added

- Long shows now list every episode instead of only the first few. Sources can be set up for this, see the guide in `docs/sources`
- An Oldest / Newest button in Sources to flip the episode order. Blend remembers your choice, an episode like 12.5 stays between 12 and 13, and Up next always plays in the right order
- Long episode lists are shown 60 at a time, with Prev, Next and a menu to jump to any range
- Subtitles now load on more sites, including players that keep them hidden until captions are switched on
- License information for the parts that come with Blend (the fonts and the WebView2 browser component) is now included in the download, and README lists the online services Blend can use

### Changed

- Source files no longer rely on built-in guesses about a particular site. If you write source files: `episodes.api` and `episodes.sveltekit` now need an `idPattern`, and the guide in `docs/sources` explains the rest
- Episode names no longer repeat the number ("Episode 12 Episode 12" now shows as "Episode 12")
- Sources keeps at most 200 pictures in memory, so scrolling through a very long show stays light
- Downloaded subtitle files are kept in a separate temporary folder for each open Blend and cleaned up automatically
- The Blend.exe file details now show the copyright
- The Lexend font notice now matches the font files, and the README names both bundled fonts (Lexend and Noto Sans Arabic)
- The unzip step for downloaded tools no longer asks PowerShell to bypass its script policy

### Fixed

- Subtitle language and on/off choices from a streamed episode carrying over to your local videos afterwards
- Subtitles you had switched off turning back on when a site offers subtitles
- A subtitle from the previous episode sometimes appearing on the next one
- The fallback build.bat leaving out the Noto Sans Arabic font
- After an episode could not be found, Blend still acting as if the old episode were playing
- Short shows opening their episode list more slowly than needed
- A few rare glitches in the Sources browser after it restarted

## 1.7.0 - 2026-12-08

### New

- Torrent batches in Up next: a whole-series torrent lists every episode, with picking and auto-advance. With TorBox or Real-Debrid only the episode you play gets a link, fetched when you play it. Rows inside a torrent sort by their full path, so season folders stay in order
- Up next continues into the next season: the last row is the first episode of the one subfolder that looks like the following season (for example PART2), and playing it moves the queue into that folder. Repeat all keeps looping the current folder
- Title language in Settings > Anime & Tracking: show anime names in English (the default) or Romaji in the rename tool, Discord, pickers and season folders. Finding the right anime does not depend on it
- Make season folders in Settings > Anime & Tracking: one folder for every airing show on your AniList or MyAnimeList Watching list, using your MAL Client ID, and optionally telling Blend which anime each folder is. Switching the title language never makes a second folder for the same show
- Mouse buttons 4 and 5 can be bound in Settings > Shortcuts (unbound by default, so holding one for 2x still works). Next video and Previous video are now labelled "video / episode" and step through the new Up next rows
- Sources tab in the stream window: import `.json` source files that describe a site (where to search, how its pages look, how to find the video), then search, browse a poster grid and episode list, and play. Every episode goes into Up next and its video is found when you play it. A language filter groups sources, pages are read by a hidden Microsoft Edge WebView2 browser that blocks pop-ups, and its window only opens when a site needs you to pass a check. No sources are included

- Built-in Encrypted DNS (DoH) in Settings > Streaming, on by default, with Cloudflare, Google, Quad9 or System default. Blend's web requests go through a small proxy on 127.0.0.1 that looks names up over HTTPS (cached, with Windows DNS as the fallback and never opening private addresses), the Sources browser gets the same choice, and when Windows can't find a video's host mpv fetches through the proxy, so nobody has to change Windows DNS settings. Quad9 only answers over HTTP/2, so Blend's own requests use Windows DNS with it, while the Sources browser does use Quad9
- Sources tab now looks like My List: the search bar first, then the source and language pills, then the same poster grid. A show that is on your loaded My List shows its watched / total pill. A source can set `search.browseUrl` to show a default grid while the search box is empty
- Sources browser: pages that fill themselves in with script are polled every 250 ms for up to 5 seconds, a site's own check gets 4 seconds to clear before the window opens, and an empty search shows the final address, page title, match count and any error under "No results"

### Changed

- Blend now uses the Microsoft.Web.WebView2 package for the Sources tab. Its runtime ships with Windows 11. Without it Sources shows a message and everything else works as before

## 1.5.0 BETA (1.5.0-beta) - 2026-12-07

**BETA:** This is a test version and may have bugs.

Everything new since the last public release (1.4.2).

### New

- Online subtitle browser (SubSource, SubDL, and OpenSubtitles v3) with Season/Episode filtering and an `L` shortcut in the Subtitles menu
- Spacebar quick-resume and a Recently played strip on the home screen, with non-black thumbnails and toggles in Settings
- My List tab in the stream window: browse your AniList and MyAnimeList Watching, Plan to Watch, and Completed lists with posters, and click any show to search your configured feeds
- Download manager and live Downloads library tab: queue background downloads with speed, ETA, cancel, retry, and a clickable progress pill in the top bar
- Linked library folders in Settings > Streaming: add extra folders (such as OneDrive or another drive) to browse alongside your Downloads folder, with OneDrive Files On-Demand safety so cloud-only files are not hydrated during scans
- Multiple named RSS search feeds in Settings > Streaming, plus a toggle to hide anime from Movies & Series results
- Optional TorBox and Real-Debrid API key integration in Settings > Streaming
- Non-blocking MyAnimeList start status prompt when starting an anime not yet marked as Watching (asked once per session)
- Crisp Arabic text rendering with bundled Noto Sans Arabic, plus multi-step Undo/Redo in text boxes

### Fixed

- Episode renamer file lock handling, auto-play next episode at end of file, and Settings input box sync when scrolling

## 1.4.2 BETA (1.4.2-beta) - 2026-12-06

**BETA:** This is a test version and may have bugs.

### New

- Extra trackers box in Settings > Streaming: add your own tracker addresses to search result magnets (blank by default)

## 1.4.1 BETA (1.4.1-beta) - 2026-12-06

**BETA:** This is a test version and may have bugs.

### New

- Recently opened list in each tab of the stream window
- Rename button in Up next, with Undo
- Smooth UI switch in Settings > General
- Optional daily update check (off until you turn it on) and a What's new window
- Up next shows pictures for streams and finished downloads

### Changed

- Blend no longer comes with a search source. Paste your own RSS feed URL with {query} in the stream window or in Settings > Streaming. A URL you already saved is kept

### Fixed

- Up next refills after a stream, after reopening a video and when you drop files
- Moving to the next streamed episode no longer saves the old position under the new one

## 1.4.0 BETA (1.4.0-beta) - 2026-12-06

**BETA:** This is a test version and may have bugs.

A new look with floating controls and smooth motion, plus the first public version of the 1.3.0 work.

### New

- Floating smoked-glass playback bar and top bar, with a redesigned seek preview and empty screen
- Smooth motion across menus, popups, Up next, Settings and the export, anime and tracker windows
- Seekbar and volume slider grow under the mouse; slim scroll bars fade away when not used
- Check for updates and one-click updating in Settings > General (only when you click it)
- RAM cache size choice for streaming, from 64 MB to 5 GB
- Experimental torrent streaming for magnet links and .torrent files, off by default in Settings > Streaming
- Movies & Series tab for Stremio add-ons you add yourself, and Download & Stream to keep a copy

### Fixed

- Ctrl+Backspace, Ctrl+Delete and Ctrl+A work in every text box

Every change and fix in 1.2.0 was made by ISdook, a collaborator on this Blend project.

## 1.2.0 BETA (1.2.0-beta) - 2026-12-05

**BETA:** This is a test version and may have bugs.

Adds AniList and MAL sync, episode renaming, Discord covers and taskbar buttons.

### New

- Sync what you watch to AniList and MyAnimeList, with Undo on every update
- Choose when an episode counts: a percentage, the outro, the end of the file, or only by hand
- Rename all episodes in a folder to a clean name so skip times can be found
- Pick from five name styles and 2- or 3-digit episode numbers before anything is renamed
- Undo the last rename from the rename window
- Optional pop-up that asks which anime it is when Blend can't tell
- Optional "Identify and rename episodes with Blend" entry in the folder right-click menu
- Anime cover on your Discord status, with the Blend logo in the corner
- Discord status shows the episode's own title, a season and episode line and a progress bar
- Discord buttons: "Get Minibar" and a link to the anime on MAL or AniList (you choose, or none)
- Previous, Play/Pause and Next buttons in the taskbar preview (can be turned off)
- Fix matches page in Settings to change, reset or add the anime for any folder
- Right-click > Anime > "Wrong anime?" to fix a match while watching
- Step-by-step guides for linking MyAnimeList and AniList inside the Connect window, with Copy buttons

### Improved

- Blend now remembers which anime each folder is, so every episode follows one choice
- Messy file names work better: digits-only names, short codes, "Part 2", "Cour 2" and _08_ style numbers
- When a name says too little, Blend uses the folder name instead of guessing
- A hand-picked anime always wins over Blend's own guess
- Renaming keeps each file's format, moves matching subtitles and keeps your resume spots and watched ticks
- Renaming the playing file lets it go and reopens it at the same spot
- Files Blend can't rename, or two files with the same episode number, are flagged and left alone
- Before the first list update for an anime, Blend shows the match so you can confirm or change it
- List updates only move forward and mark Completed on the last episode
- Updates made while offline wait and are sent later
- The Discord progress bar stops when you pause and shows "Paused at" the right time
- The Discord status updates sooner after pause, seek, speed change or a new episode
- Sharper anime cover on Discord: the full-size poster is sent
- The "Get Minibar" button is always shown; the anime page button keeps its own setting
- Connecting AniList or MAL no longer freezes the window, and an expired sign-in tells you to reconnect
- Blend's log now says why a list sync waited, was skipped or failed, so problems are easy to report
- Modern Windows "Select Folder" window everywhere Blend asks for a folder
- Drag a folder or a file onto the rename window to work on that folder
- Blend remembers the last folder you picked

### Fixed

- The "which anime is it" pop-up never appeared for files on the Desktop
- The Desktop folder was mistaken for the anime "Desktop Cinderella"
- Some buttons on the "which anime is it" pop-up were cut off
- Picking an anime for one Desktop or Downloads video no longer labels every video there as that anime
- In folders with different shows, a pick only covers files with the same name
- The rename tool no longer pre-ticks every file in mixed folders, and never on the Desktop or in Downloads
- A list update could go to the wrong anime after you fixed a match in a mixed folder
- Episode numbers past a season's end (like ep 25 of a 23-episode season) no longer mark it Completed
- One-word folder names like "Clips" no longer match a random anime
- An episode number higher than the anime's episode count no longer gives a wrong match
- Fixing a match now takes the wrong anime off your list instead of leaving it as Planning
- Two Blend windows no longer erase each other's folder matches
- Renaming in one Blend window no longer erases resume spots saved by another
- Messages in the anime pop-up and the confirm window are no longer cut off
- A wrong AniList token is refused when you connect, instead of failing every sync later
- Undo keeps the files it couldn't put back, so pressing it again finishes the job
- Undo now lets go of a playing file in another folder before renaming it back
- An episode that was due to sync while another sync was running is no longer skipped
- An offline update could be lost if it was added while the queue was being sent
- Settings no longer freezes while moving progress between anime

### Known limits

- MAL syncing was checked with a real account; AniList was only tested against copies of its answers
- Connecting a list needs your own free AniList or MAL app ID
- The linking guides follow Blend's sign-in steps but were not tried with a new MAL or AniList account
- Discord accepts both buttons, but only other people see them; not yet checked from a second account
- Discord shows the anime cover as a square, so the top and bottom of the poster are cut off
- The season and episode line (S1E1) has not been seen on a real profile yet
- The Discord progress bar can keep moving for a few seconds after you pause
- The taskbar buttons were added by Windows, but have not been pressed by hand yet
- A folder holds one hand-picked anime, so picking a second show on the Desktop replaces the first
- On Windows 11 the folder menu entry is under "Show more options"
- Turn the folder menu entry off before deleting Blend, or it stays in the menu
- Kitsu and Simkl are not supported
