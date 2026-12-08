Blend sources: how to write one
================================

A source is one .json file that tells the Sources tab how to use a site. It is only data: Blend never runs
anything from it. Only use sites you have the right to use, such as a library you host yourself or a service
that offers its own API.

Install: Sources tab > Import .json source, or copy the file into %APPDATA%\Blend\sources.
A file with a problem is skipped, and the toast names the file and says why.
Start from example-source.json in this folder. Its address is a placeholder (example.test) and will not work.

Top level
  id          1 to 40 letters, digits, - or _. Must be unique. Used for the file name and Up next rows.
  name        Shown on the source's pill.
  lang        Language code such as en or ar. Sources are grouped and filtered by it.
  baseUrl     The site's address (http or https). Relative links are joined to it.
  headers     Optional. Sent with page requests to the site, and passed on to the video.
  blockHosts  Optional. Hosts whose requests are dropped (ads, trackers). Blend ships none.
  malId       Optional. A selector (or, for JSON sources, a path) on the episodes page that gives the MyAnimeList id.
  serverSteps Optional. Selectors clicked in order on the episode page before the video address shows up.
  sniff       Optional. urlPatterns: parts of an address that mark the video. Default: .m3u8 and .mp4.

search (one of item or jsonPath)
  url         The search address. {query} is replaced by what you typed.
  item        HTML pages: a CSS selector for each result.
  jsonPath    JSON answers: where the list of results is, for example data.results
  title       Romaji title.            titleEnglish  English title (optional, used when there is no romaji one).
  poster      The picture (optional).  link          The show's page.   malId  The MAL id (optional).

episodes (one of selector or jsonPath)
  selector    HTML pages: a CSS selector for each episode.
  jsonPath    JSON answers: where the list of episodes is.
  number      The episode number (optional; found in the text).   title  The episode title (optional).
  link        The episode's page.
  nextPage    Optional. Where the next page of episodes is. Blend follows it, up to 30 pages.

Fields
  HTML pages: "css selector" gives the text, "css selector@attribute" gives an attribute, for example "a@href".
              The selector is looked up inside each item (or the item itself).
  JSON:       a path of names and numbers separated by dots, for example "title.romaji" or "list.0.url".

How a page is read
  Pages load in a hidden browser (Microsoft Edge WebView2) with its own profile. Pop-ups are blocked. If a site
  asks you to pass a check, the browser window opens so you can do it yourself; Blend never does it for you.
  Links that are not http or https (javascript:, data:) are ignored.
