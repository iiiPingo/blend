# Blend 1.7.0

## New

- Torrent batches in Up next: a whole-series torrent lists every episode, with picking and auto-advance. With TorBox or Real-Debrid only the episode you play gets a link, fetched when you play it
- Up next continues into the next season's folder (for example PART2). Repeat all keeps looping the current folder
- Title language in Settings > Anime & Tracking: English (the default) or Romaji, wherever an anime's name is shown
- Make season folders in Settings > Anime & Tracking: one folder for every airing show on your AniList or MyAnimeList Watching list, with an option to tell Blend which anime each folder is
- Mouse buttons 4 and 5 can be bound in Settings > Shortcuts. Unbound, holding one still gives 2x speed
- Sources tab in the stream window: import `.json` source files, then search, browse and play. Episodes go into Up next. No sources are included, and the tab needs the Microsoft Edge WebView2 runtime that comes with Windows 11

- Built-in Encrypted DNS (DoH) in Settings > Streaming, on by default: Cloudflare, Google, Quad9 or System default, so you never need to change Windows DNS settings
- The Sources tab matches My List (search first, same poster grid, your watched / total progress on cards), a source can show a default grid with `browseUrl`, and an empty search tells you why

## Notes

- Blend now includes the Microsoft.Web.WebView2 package, so the download has a few extra DLLs next to Blend.exe. Keep them together.
- The download includes LICENSE, NOTICE, FONT-LICENSE.txt and the WebView2 license files. Blend is free for non-commercial use under the PolyForm Noncommercial License 1.0.0.

Download Blend-1.7.0.zip, unzip it and run Blend.exe. Your history and settings are kept.
