# Changelog

Plugin versions carry the Jellyfin major version first: `10.x.y.z` is the build for Jellyfin 10.10, `12.x.y.z` the
build for Jellyfin 12 (design §13a). Both come from the same release.

## 0.21.0 — 2026-12-19 (builds 10.0.21.0 and 12.0.21.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.21.0

- **Moving over from Plex.** An admin can bring in everyone's watch history from a Plex server they own, under Past
  history on the settings page: sign in with Plex, match each Plex account to a person here, look over what it would
  add, and import. Films and TV, each play on the day Plex recorded it and counted as the whole film or episode, as
  Plex keeps no time watched. Plays from after recording began here are kept too, as they happened on Plex. The Plex
  sign-in is kept in memory only, and ends after an hour unused. One import for everyone, which can be undone.

## 0.20.0 — 2026-12-17 (builds 10.0.20.0 and 12.0.20.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.20.0

- **Deleted accounts: their history can be removed.** A new setting under Keeping, *Remove a person's history when their
  account is deleted*, off by default. When it is on, deleting an account in Jellyfin removes everything Companion keeps
  for that person: watch history, imports, ratings and reviews, quiz scores and the app's data. Skip segments and
  black-bar measurements they sent stay, for everyone. Turning it on also removes the history of accounts already
  deleted, and each night it catches any account deleted while Jellyfin was restarting. When it is off, nothing changes:
  a deleted account's history is kept.

## 0.19.0 — 2026-12-16 (builds 10.0.19.0 and 12.0.19.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.19.0

- **Black bars: one stray frame no longer sets them.** Each file is measured at 8 points; three quarters of them have to
  agree, or 8 more points are taken and three quarters of all 16 have to. A taller picture than the majority's counts
  only if it is still there 30 seconds either side, so an IMAX sequence keeps its picture and a title card is ignored. A
  file whose shape keeps changing is not cropped. A dark frame whose bars are lopsided does not count, so dark
  scenes no longer outvote the rest. Every file is measured again once, at night, after updating.

## 0.18.1 — 2026-12-12 (builds 10.0.18.1 and 12.0.18.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.18.1

- **Tailscale on a Synology is found.** `GET /RemoteAccess` now asks Tailscale itself for the server's address and
  MagicDNS name, through the socket Tailscale's own `tailscale status` uses. On a Synology, Tailscale usually runs
  without a network interface, so 0.18.0 reported none there. The new `Tailscale.Userspace` says when Tailscale has no
  interface of its own. Where Jellyfin may not read Tailscale's socket, the reason goes in Jellyfin's log once.

## 0.18.0 — 2026-12-11 (builds 10.0.18.0 and 12.0.18.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.18.0

- **For apps: how this server is reached from outside**, for JellyMold's Remote access page. `GET /RemoteAccess` says
  whether Jellyfin allows remote connections and which networks it counts as its LAN, whether an address filter is on,
  the published server addresses (including one set by `JELLYFIN_PublishedServerUrl`), the base URL, the networks the
  server is on, its Tailscale address, and whether it runs in a container. Any signed-in person can read it. `/Info` lists
  `remoteAccess`.

## 0.17.1 — 2026-12-10 (builds 10.0.17.1 and 12.0.17.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.17.1

- **"Movie", never "film", wherever Companion shows text to people**, as JellyMold now does: on the stats page on the
  web (*Movies*, *Top movies*, *Latest movies*, *All · Movies · Shows*, *Movies and episodes you started but did not
  finish*), on the settings page, in Jellyfin's scheduled tasks and the Letterboxd import's notes, and in the messages
  an app may show (*Movies, episodes, seasons and shows can be rated, and nothing else*). Those messages, and the
  ratings task's description, say show where they said series. Log lines and the API's names are unchanged.

## 0.17.0 — 2026-12-10 (builds 10.0.17.0 and 12.0.17.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.17.0

- **The stats page on the web says "show", as JellyMold now does.** A whole programme is a show, then its seasons and
  episodes: *Shows finished*, *Shows* and its page, *Top shows* on the card to share, *No shows watched this month*, and
  *All · Films · Shows* above the calendar and the chart, where 0.16.0 said series and TV. The page's Shows list is at
  `#shows`; `#series` still opens it. The settings page's MDBList note says shows too.
- **Include unfinished, under the watch history's summary**, as JellyMold has it. On, as before, the summary under the
  calendar and the chart counts every film and episode started; off, only those finished that day, as the stats count
  them, and the usual week with them. The calendar and the chart still show everything started; the picture to share
  follows the switch. Remembered in the browser.
- **For apps:** each entry of `GET /Days` says `FinishedThatDay`.

## 0.16.0 — 2026-12-10 (builds 10.0.16.0 and 12.0.16.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.16.0

- **The stats page on the web has periods, sharing, a calendar and a chart**, as JellyMold's stats page does. *This
  month*, *This year* and *All time* (and *Last year*, in the first fortnight of January) for the whole page. **Share**
  makes a picture of the figures, with the person's ratings, top series, latest films or streaks as they choose, to share,
  copy or save. *Full watch history*, under *Recently watched*, opens a month's calendar with each day's posters, and a
  chart of how much was watched each day of a month or each week of a year, each with what the month or year adds up to
  and a picture of it to share. Sharing and copying need the page on https or on the server's own computer; elsewhere,
  the picture can be saved.
- **For apps:** `/Summary`, `/Films` and `/Series` take `From` and `To` for a period, counted as JellyMold counts one,
  and `GET /Days` gives the watch history a day at a time. Listed in `/Info` as `statsPeriods`.

## 0.15.1 — 2026-12-09 (builds 10.0.15.1 and 12.0.15.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.15.1

- **New stars on a long review keep its whole words.** A device that holds only the start of a long review — JellyMold
  shows 700 characters, and its iCloud copy is cut to fit — could give it new stars before reading the whole words,
  and send the cut words with the new rating, which replaced the whole review. Words sent back as JellyMold cuts them
  (their start ending in "…", or exactly their first 700 characters) now keep the whole words held, taking only the
  new stars and time, when the review held is longer than 700 characters.

## 0.15.0 — 2026-12-09 (builds 10.0.15.0 and 12.0.15.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.15.0

- **Letterboxd ratings and reviews.** The Letterboxd import takes the whole export zip as well as one of its files, and
  brings in each film's rating and newest review as the person's own review, beside the history it already brought in.
  The latest rating wins, so one made in JellyMold since stays. Reviews are kept whole, however long; JellyMold shows
  the first 700 characters. A review with no stars is left out unless the person chooses to bring it in at half a star,
  which the preview offers. Undoing the import takes its ratings back, unless they have been changed since.
- **Films Letterboxd names are looked up on TMDB** when the library has nothing under that title and year, through the
  server's own TMDb provider: a film here under another title is found, and one not here is kept with its TMDb id.
- **`ratings.csv` and `reviews.csv` no longer make up history.** Given to the Letterboxd import on their own before,
  their dates — when a film was rated — were read as viewings.
- **A review's words may be up to 100,000 characters** (700 before), so a long Letterboxd review travels whole between
  a person's servers. `/Info`'s `Reviews.TextCharacters` says so. The same review sent back cut short keeps its whole
  words.
- Schema version 8: two columns added, so undo knows which ratings an import wrote.

## 0.14.0 — 2026-12-08 (builds 10.0.14.0 and 12.0.14.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.14.0

- **A film is no longer counted twice when the player closes at its end.** A report of a finished film at its very
  last second, with nothing played, could become a second viewing completed on the spot, crediting the whole running
  time again: *Better Man* read as watched twice and twice its length. A play that starts past the completion point
  now earns no viewing of its own, and a "watched" tick that comes with it adds nothing where the film is already
  finished. Seeking to the end of a film still completes it. Viewings already recorded this way are left in place;
  JellyMold no longer counts them.
- **Titles outside the library, for apps with no Seerr.** `GET /JellyMold/v1/Titles/Search` and
  `GET /JellyMold/v1/Titles/Series/{tmdbId}/Seasons` search TMDb through the server's own provider, for any signed-in
  person. `/Info` lists `titleSearch`.
- **A file chaptered by the clock is recognised when its last few chapters are short.** The real *Yellowjackets* files
  end in two short chapters after five of ten minutes, which the first version of the rule did not count as a grid:
  0.13.0 still removed their ten-minute intros, as too long, but would have kept learned credits on them. The short
  chapters at the end are now set aside before the rest are compared, as JellyMold now does, line for line.

## 0.13.0 — 2026-12-03 (builds 10.0.13.0 and 12.0.13.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.13.0

- **No more skipping ten minutes of a show.** JellyMold learns a show's title sequence as the chapter that runs the same
  length every episode. A file chaptered by the clock (*Yellowjackets*, a chapter every ten minutes) has every chapter the
  same length, so JellyMold took a whole ten-minute chapter for the intro and shared it here, and Jellyfin offered every
  app in the house to skip it. The plugin now refuses a learned intro or credits on such a file, and a learned intro
  longer than three minutes, by JellyMold's own rule; the rest of what an app sends is kept, and `POST /Segments` lists
  what it refused. On first starting this release, it removes, once, any it already holds, has Jellyfin forget them
  too, and names each one in the log. Every other skip segment stays.
- **Seasons can be rated**, as well as films, episodes and whole shows: by JellyMold's rating sheet, by item or by
  title from another server, found in this library by the show and the season's number (Specials included), never by
  name. Rating a season counts nothing as watched. `/Info` lists `seasonReviews`.

## 0.12.0 — 2026-12-01 (builds 10.0.12.0 and 12.0.12.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.12.0

- **A whole season says so.** A notice of new episodes now says how long each of its seasons is, looked up on TMDB
  through Jellyfin's own TMDb client, so a phone hears *Season 1 is ready to watch, all 10 episodes* rather than
  *Episodes 1 to 10 of season 1*, which read as though more might follow; and part of a season says *of 9*. Nothing
  new to set up: no key, no setting, and TMDB is asked only about shows somebody wants to hear about. Where the length
  cannot be found, the notice goes without it, as before.
- A double episode (one file holding two) is told about as both its episodes.

## 0.11.1 — 2026-12-01 (builds 10.0.11.1 and 12.0.11.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.11.1

- **Settings open again on Jellyfin 12.** The plugin's *Settings* button opened JellyMold Stats instead. The settings
  page now has its own item in the dashboard's menu, *JellyMold Companion*, above *JellyMold Stats*.

## 0.11.0 — 2026-11-30 (builds 10.0.11.0 and 12.0.11.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.11.0

- **Your record from other servers.** Someone who watches on more than one server can keep everything they rate and
  watch on the one JellyMold prefers: JellyMold sends it what they rate and watch elsewhere. It is matched to this
  library's own copies where it has them, kept with what the other server said where it does not, and counted in their
  stats here, streaks included; it stays after they are signed out of the other server, and when the same film arrives
  here later it is recognised. Nothing counts twice. `/Info` lists `reviewsByTitle` and `otherServerHistory`.
- **One review a title.** A rating is found by what the film or episode is, not by which copy of it: rate a better rip,
  or the copy here of something rated elsewhere, and it is the same review.
- The stats page says *Watched on another server* for those, rather than *No longer in your library*, and the CSV export
  has a last column, `server`.

## 0.10.1 — 2026-11-30 (builds 10.0.10.1 and 12.0.10.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.10.1

- **Longer reviews.** A review's words can be up to 700 characters, from 280, to match JellyMold, whose share card now
  grows to hold them. They are one paragraph: line breaks become spaces, as JellyMold keeps them. Release 0.10.0 refused
  a rating whose words were longer than 280, so JellyMold could not keep it on the server. `/Info` now says the limit
  (`Reviews.TextCharacters`), so JellyMold fits its words to an older server instead.

## 0.10.0 — 2026-11-30 (builds 10.0.10.0 and 12.0.10.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.10.0

- **Ratings and short reviews, kept on your server.** The ratings each person gives in JellyMold — half stars out of
  five, for films, episodes and whole series, with a few words if they like — are kept on their own server: private to
  them, there whatever device or app they use next, kept when the film or show leaves the library, and in their export.
  The rating made last wins, whichever device reaches the server first. Deleting one deletes its words too. `/Info`
  lists `reviews`.
- **Whether you're linked to Trakt.** `/Info` now tells each person whether Jellyfin's Trakt plugin is on the server
  and whether they have linked their Trakt account to it, which the Trakt plugin tells only admins, so JellyMold can
  send ratings to Trakt through it or say who to ask. Only that yes or no is read; the Trakt plugin's keys are never
  copied, kept or shown.
- **Downloads are counted.** From this release the manifest sends each zip download through a small Cloudflare
  Worker, which counts it (the release, the build and the Jellyfin version, nothing about who) and passes it on to the
  same zip on GitHub. Nothing changes on a server, and the plugin sends nothing for this.

## 0.9.0 — 2026-11-27 (builds 10.0.9.0 and 12.0.9.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.9.0

- **New episodes, for JellyMold's notifications.** Seerr tells JellyMold when a requested show is complete, never when
  an episode arrives. The plugin now does: when an episode arrives of a show somebody on the server requested through
  Seerr and asked JellyMold to tell them about each episode of, it tells JellyMold's notification service, which sends
  their phone a notification. A season added in one scan is one notification. Only those shows are sent, and only the
  show's name and ids, and each episode's season, number, title and id; nothing else in the library leaves the server. On
  by default; *Tell JellyMold apps about new episodes* on the settings page turns it off. `/Info` lists
  `episodeNotifications` while it is on.

- **The server's clock, for allowed hours.** Jellyfin keeps an account's allowed hours (Parental control › Access
  schedule) on the server's own clock and never tells apps which time zone that is. `/Info` now says, so JellyMold can
  warn a viewer five minutes and one minute before their time ends, and say when they can watch again, even when the
  server runs on a different clock from the household (a Docker container left on UTC, say).

- **Subtitles on time after a resume, on Jellyfin 10.10.** In CarPlay and HomeView, a film or episode resumed
  partway through, or jumped far ahead or back, showed its subtitles late by however far into the film the video
  began — minutes, so none were seen. Jellyfin 10.10 starts the video's clock again wherever it begins; the subtitle
  pieces now say where that was. Jellyfin 12 was not affected.

## 0.8.0 — 2026-11-19 (builds 10.0.8.0 and 12.0.8.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.8.0

- **Updates finish themselves.** Jellyfin installs new versions of the plugin by itself but never restarts for them,
  so a server nobody restarts went on running the old version for months. The plugin now restarts Jellyfin to finish
  its own update, once per version, in quiet hours on the server's clock: from 04:00 for three hours, only while
  nobody is playing and no scheduled task is running, or else the next night. Each restart is in Jellyfin's activity
  log. The time can be changed, or the restart switched off, in a new *Updates* section of the settings page.
- **Never with Playback Reporting installed.** On Jellyfin 10.10.7, Jellyfin's own restart stops a server with
  Playback Reporting instead of restarting it (its Restart button does the same). Such a server is told instead: the
  settings page says a new version is waiting, and to restart Jellyfin where it runs.
- The settings page says at the top when a new version is waiting, and when it will start working. `/Info` reports
  the same as `Update`, for apps to tell admins.

## 0.7.0 — 2026-11-19 (builds 10.0.7.0 and 12.0.7.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.7.0

- **Subtitles on time in CarPlay and HomeView.** Players that draw Apple's own subtitles from Jellyfin's stream —
  CarPlay, HomeView, an Apple TV under AirPlay — show every line about ten seconds late, because Jellyfin times its
  subtitle pieces for a different kind of video from the one it sends them (Jellyfin's own fix is in no release yet,
  and Jellyfin 10.10 will never have it). The plugin serves Jellyfin's stream with its own subtitles, timed right and
  in 6-second pieces so lines appear sooner and catch up faster after a scrub. JellyMold uses it where the plugin is
  installed; nothing to switch on.

## 0.6.0 — 2026-11-19 (builds 10.0.6.0 and 12.0.6.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.6.0

- **Ratings from other sites.** With an MDBList API key (free from mdblist.com) on the settings page, the plugin
  fetches each film's and series' ratings from IMDb, Rotten Tomatoes (critics and audience), Metacritic, TMDb,
  Letterboxd, Trakt, Roger Ebert and MyAnimeList, so JellyMold can show the one each viewer prefers. New titles a few
  minutes after they arrive, anything an app asks for at once, and the rest nightly (*Fetch ratings*, 02:00); each
  title again a month later. It uses at most half the key's daily allowance, and a hundred titles go in each request.
  Only titles' ids are sent to MDBList. The key is checked with MDBList when it is saved, and apps are offered the
  ratings only once it has been accepted.

## 0.5.0 — 2026-11-16 (builds 10.0.5.0 and 12.0.5.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.5.0

- **Your stats on the web.** Each person can see their stats in any browser at `/JellyMold/Stats` on the server's
  address, laid out as the JellyMold app shows them: the *Watched* card with the time, watching streaks, films and
  series (every one a level deeper), recently watched, and each year. It uses the browser's Jellyfin sign-in where there
  is one, or its own form; admins can choose whose stats to see. Nothing to install, and it loads nothing from anywhere
  else.
- At the top of the page, a banner for the JellyMold app: its icon, a line about it, and *Get the app*. Hiding it
  hides it for good in that browser.
- An admin's menu of whose stats to see lists every account on the server, starting with their own, and anyone
  recorded whose account has since been deleted.
- **JellyMold Stats in the dashboard.** Admins find the same page in the dashboard's menu, under *Plugins* beside
  Playback Reporting's, signed in with the dashboard's own sign-in and drawn in the dashboard's theme.
- **JellyMold Stats in everyone's menu.** A link to the page in the side menu of Jellyfin in a browser, for everyone,
  not only admins, on from the start. The plugin adds it to the web client's menu as Jellyfin sends it, without
  touching Jellyfin's files, so Jellyfin's updates do not remove it. Browsers are told to check that menu each time
  Jellyfin opens, so the link appears or goes at once; a browser that opened Jellyfin before this update needs one
  hard reload.
- The settings page has a *Stats on the web* section: the page's address, and a button that takes the link out of
  everyone's menu (or puts it back).
- The settings page's note that the plugin is made for JellyMold is now the first thing under its title.

## 0.4.1 — 2026-11-14 (builds 10.0.4.1 and 12.0.4.1)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.4.1

- The settings page opens with a short note that the plugin is made for JellyMold, the Jellyfin app for iPhone, iPad
  and Apple TV, with a link to it on the App Store.

## 0.4.0 — 2026-11-14 (builds 10.0.4.0 and 12.0.4.0)

https://github.com/darkejon/jellymold-companion/releases/tag/v0.4.0

- **A play resumed as the plugin first starts carries on its viewing.** On JRDisk an app resumed an episode half a
  second before the baseline was taken. The play became a second viewing beside the baseline's half-watched one, and
  finishing it would have credited the first six minutes twice. A play now looks again for a viewing to join when it
  first counts, not only when it starts.
- **Undoing an import keeps what was played since.** If live play had carried on one of its entries (an episode
  half-watched at install and finished later), undoing the import used to stop that play counting too, and importing
  again did not bring it back. Now the played part is kept as an entry of its own, credited the time played (or the
  running time, if it was finished while being played); only what the import said stops counting. A play still going
  during the undo carries on in that entry. Importing the same records again leaves it to live recording.
- An undone import's own entries, where one had replaced another, no longer have their sessions counted again.
- The settings page says "1 session, 1 person", not "1 sessions, 1 people".
- `tools/package.sh` refuses to build code that is not committed, so each build's stamp names the commit it came from.
  The 0.3.0 zips are stamped `f2a785a`, the 0.2.0 commit: they were built before the 0.3.0 code was committed. What
  is in them is 0.3.0.
- **Black bars measured once per file**, so JellyMold opens a widescreen film already cropped, the first time too
  (design §16 idea 11). Jellyfin's own ffmpeg looks at one keyframe at each of 12 points across the running time and
  keeps the smallest bars seen. New files are measured a few minutes after they arrive, anything an app asks for at
  once, and the rest of the library for up to two hours a night. Apps can report what they found for a file not
  measured yet; the plugin's measurement always wins. On until switched off, under *Helping Jellyfin*.
  `GET`/`POST /Items/{itemId}/PictureCrop`.
- Schema 4, by migration: black bars.
- **The settings page no longer shows music and audiobook settings** (whether to record them, and their shortest
  plays), as no app plays them yet. Both are still recorded, with the settings they had.
- **Both *Helping Jellyfin* switches are now on by default**: preparing subtitles ahead of time, and putting the
  resume point back after an app vanishes mid-play (Jellyfin 10.10). On a server where the settings page was saved
  with them off, they stay off.
- On the settings page, the *Undo* button beside an import is readable in the dark theme, a finished import says
  "699 added" rather than "699 to add", and *Import for* is shown only when the server has more than one person.
- **Undo on the settings page works.** It waited for an answer Jellyfin's confirmation never gives (on 10.10 and 12
  alike), so clicking it did nothing.
- **Previews nobody imported are no longer listed** under *Imports so far*, and are cleared after a day. Looking an
  import up no longer depends on it being among the newest 200.
- 148 unit tests. Checked live on Jellyfin 10.10.7 (Docker): a letterboxed test film measured exactly, the 16:9 ones
  as having no bars, an app's report given until the plugin measured, and the nightly task.

## 0.3.0 — 2026-10-30 (builds 10.0.3.0 and 12.0.3.0)

The first published release: https://github.com/darkejon/jellymold-companion/releases/tag/v0.3.0

Phase 3: the extra features chosen from design §16. Supersedes 0.2.0, which was never published.

- **A store for each person and one for the household** — documents an app keeps on the server, written only if still
  the version read, with a change feed. Settings and quiz records sync without iCloud; quiz rounds (`quiz-round:…`)
  and chapter names (`chapters:…`) are shared by every device in the household.
- **Quiz results and a household leaderboard**, per programme or overall. Nobody's results are shown to anyone else
  until they choose to share them.
- **Learned skip segments published to Jellyfin**, so every app on the server shows Skip for an intro JellyMold found.
- **Putting the resume point back after an app vanishes mid-play** (Jellyfin 10.10; Jellyfin 12 fixed it itself). Off
  until switched on: the one feature that writes Jellyfin's own watch data. It applies Jellyfin's own rule to the
  viewer's real position, so it undoes the guess and nothing else.
- **Subtitles prepared ahead of time**: a nightly task extracts new items' embedded subtitles through Jellyfin's own
  extraction. Off until switched on.
- **The home screen in one request**: Continue Watching, Next Up and the newest in each library, as Jellyfin's own items.
- Schema 3, by migration: documents, quiz results and sharing, segments.
- 114 unit tests. Checked live on Jellyfin 12.1 and 10.10.7: the stores and their clashes, the leaderboard's opt-in,
  a learned intro reaching Jellyfin's segment list, the home screen.

## 0.2.0 — never published (builds 10.0.2.0 and 12.0.2.0)

Phase 2: importing past history (design §8).

- **Each person's baseline from Jellyfin's own watch state**, taken automatically once — shortly after the server
  starts, and for anyone added later. Everything already watched counts, credited its running time; anything under way
  at its position.
- **Playback Reporting's database**, read directly when it is on the server (admin only): real dates and seconds,
  gathered into viewings, deleted episodes rebuilt from their names, local times converted with the server's zone.
- **Files**: a Trakt export (history or watched JSON), Letterboxd's diary or watched list, and a documented CSV.
- **Every import previews first**, commits exactly what it showed, adds nothing when run twice, skips anything dated
  after recording began, recognises the same viewing from two sources (the better one counts; the other is kept), keeps
  media not in the library, and can be undone — and redone.
- **The settings page** gains a *Past history* section: Playback Reporting, file imports for any person, the list of
  imports with undo.
- **Audiobooks split into chapter files** count as one book, finished when its last file is.
- Schema 2: media known only from an import, and each import's preview. Added by migration; nothing removed.
- 93 unit tests. Checked live: the baselines on Jellyfin 12.1 and 10.10.7; on 10.10.7 a real Playback Reporting
  database, a Letterboxd file that duplicates it, and undo.

## 0.1.0 — never published (builds 10.0.1.0 and 12.0.1.0)

The first build: Phase 1 of the design.

- **Records every playback, per person**, from any app: films, episodes, other videos, music and audiobooks. Events,
  sessions and viewings (design §3), with a snapshot of each item kept so the record outlives the file.
- **The counting rules** (§5): actual time from position, not the clock; completion at the server's resume setting
  (audiobooks with five minutes left, songs at half or four minutes heard); credited time; rewatches; short plays kept
  but uncounted; repeat-one loops counted each time round.
- **The awkward cases** (§6): Jellyfin's invented progress ignored; idle stops ended at the last real position, and
  reopened if the app comes back within half an hour; sessions that end with no stop; server restarts; ticks from
  people, from JellyMold and (on Jellyfin 12) from other versions of a film told apart; a tick taken back within a day
  retracted.
- **The API** (docs/api.md): Info, Summary, Films, Series, History, per-item history, the change feed, sessions with
  their events, offline sessions, export. Per person by default; admins may name anyone.
- **The database** (§10): SQLite under Jellyfin's data path, migrations that only add, a nightly backup task keeping
  seven daily and four weekly copies, an integrity check at startup that restores the latest backup if it fails.
- **The settings page**: what and who to record, the shortest play that counts, retention, backups, export.
- 71 unit tests; an end-to-end check passed against Jellyfin 12.1 (the local server) and 10.10.7 (Docker), including
  per-person access.
