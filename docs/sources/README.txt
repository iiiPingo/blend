Blend sources: how to write one
================================

A source is one .json file that tells the Sources tab how to use a site. It is only data: Blend never runs
anything from it. Only use sites you have the right to use, such as a library you host yourself or a service
that offers its own API.

Install: Sources tab > the + pill (pick one or more .json files), or copy the file into %APPDATA%\Blend\sources.
Adding a file whose id is already installed replaces that source. The x on a source's pill (or right-click > Delete
source) deletes its file after asking.
A file with a problem is skipped, and the toast names the file and says why.
Start from example-source.json in this folder. Its address is a placeholder (example.test) and will not work.

Top level
  id          1 to 40 letters, digits, - or _. Must be unique. Used for the file name and Up next rows.
  name        Shown on the source's pill.
  lang        Language code such as en or ar. Required, but the Sources tab no longer filters by it.
  baseUrl     The site's address (http or https). Relative links are joined to it.
  headers     Optional. Sent with page requests to the site, and passed on to the video.
  blockHosts  Optional. Hosts whose requests are dropped (ads, trackers). Blend ships none.
  malId       Optional. A selector (or, for JSON sources, a path) on the episodes page that gives the MyAnimeList id.
  serverSteps Optional. Selectors clicked in order on the episode page before the video address shows up.
  sniff       Optional. urlPatterns: parts of an address that mark the video. Default: .m3u8 and .mp4.

search (one of item or jsonPath)
  url         The search address. {query} is replaced by what you typed.
  browseUrl   Optional. A page read with the same selectors and shown as the default grid while the search box is empty.
  item        HTML pages: a CSS selector for each result.
  jsonPath    JSON answers: where the list of results is, for example data.results
  title       Romaji title.            titleEnglish  English title (optional, used when there is no romaji one).
  poster      The picture (optional).  link          The show's page.   malId  The MAL id (optional).

episodes (one of selector or jsonPath)
  selector    HTML pages: a CSS selector for each episode.
  jsonPath    JSON answers: where the list of episodes is.
  number      The episode number (optional; found in the text).   title  The episode title (optional).
  link        The episode's page.
  thumbnail   Optional. The episode's picture, for example "img@src" ("poster" works as another name for it). A relative address is
              read against baseUrl. Without one, or when it won't load, the episode card shows a play button instead.
  sveltekit   Optional. For a SvelteKit site that writes a show's whole episode list into its server-rendered page as a script
              (__sveltekit_xxx.resolve(4, () => ...)). That page's scripts are read first; with fewer than "minimum" episodes (default 20) in
              them, the player page named by "page" is fetched from inside the browser, without opening the player, and read the same way.
                "idPattern" required: a pattern that finds the id (group 1) and, optionally, the slug (group 2) in the show's link,
                            e.g. "/(?:info|watch)/([^/?#]+)(?:/([^/?#]+))?"
                "page"      optional: the address of that player page, with {origin}, {id}, {slug} or {/slug} (the slug with its slash, or nothing).
                            Without it only the show's own page is read.
                "watch"     optional: each episode's page, with {origin}, {id}, {number}, {slug} and {/slug}, e.g. "{origin}/watch/{id}{/slug}?ep={number}".
                            Without it only episodes whose data gives a link are listed.
                "minimum"   optional, default 20.
              Picture addresses from image.tmdb.org are asked for at 500 pixels wide. A list of "minimum" or more is used as it is; a shorter
              one is compared with "api" and the page's own cards, and the longest wins.
  api         Optional. For a long show on a page that only lists a few episodes at a time: the JSON address the site's own page gets the whole
              list from (the selector above is the fallback).
                "url"       the address, with {id} in it; it may start with {origin} (the show page's site) or {base} (baseUrl),
                            e.g. "{origin}/api/shows/{id}/episodes?limit=1000"
                "idPattern" required: as for sveltekit
                "watch"     optional: the episode page when the JSON gives no link, as for sveltekit
              The list may be a root array or sit under data, episodes, results or the like; every episode is kept once per number, with the number,
              title, thumbnail and page read from number/episode, title/name, image/thumbnail and url/link. A page-by-page answer is followed (cursor,
              next address or page numbers). Blend shows long lists 60 at a time, with an Oldest/Newest first button.
  nextPage    Optional. Where the next page of episodes is. Blend follows it, up to 30 pages.

Fields
  Several selectors can be listed with commas, "img[data-src]@data-src, img.card@src": each is tried in order and the first with a value wins.
  (JSON answers do the same with property paths: "romaji, name".) A search page is waited for, up to 5 s, until an item has both
  a title and a link, so pages that fill their cards in with script work; if items match but none qualifies, the log says which field is empty.
  HTML pages: "css selector" gives the text, "css selector@attribute" gives an attribute, for example "a@href".
              The selector is looked up inside each item (or the item itself).
  JSON:       a path of names and numbers separated by dots, for example "title.romaji" or "list.0.url".

How a page is read
  Pages load in a hidden browser (Microsoft Edge WebView2) with its own profile. Pop-ups are blocked. A page that
  fills itself in with script gets up to 5 seconds to show its results. If a site shows a check, Blend waits 5
  seconds for it to clear by itself; if it does not, the browser window opens so you can pass it yourself. Blend
  never answers a check for you. When a search finds nothing, the line under "No results" says where the browser
  ended up, the page title, how many items matched and the first words the page showed, which is what you need to
  fix a selector.
  Lookups go through the built-in encrypted DNS when it is on (Settings > Streaming).
  Links that are not http or https (javascript:, data:) are ignored.
