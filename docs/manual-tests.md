# Manual tests

What the automated checks cannot judge: a person, a real app, and time passing. Run on the **local test server**
(Jellyfin 12.1 on this Mac, `http://localhost:8096`), where Phase 1 is already installed. The settings page is at
**Dashboard → Plugins → JellyMold Companion**; its first line says what has been recorded.

To read what was recorded, as any signed-in user, in a browser on the server's address:
`/JellyMold/v1/History` and `/JellyMold/v1/Summary?tz=Europe/London` (the web client's sign-in carries over only when
you are signed in on the same browser; the settings page's figures are the quickest check).

## Phase 1 — 2026-10-30

| # | Do this | Expect |
|---|---|---|
| 1 | Open the settings page | "Recording." and the counts; the completion line says 90% (music and audiobook settings are not shown since 2026-11-14) |
| 2 | In the web client, play a film for two minutes, pause for a minute, play one more, stop | One entry under way, about three minutes of actual time; the pause not counted |
| 3 | Play an episode, skip to near the end, let it play past 90%, stop | The episode watched, credited its full running time |
| 4 | Tick a film you have not played as watched | It counts as watched, with no time added |
| 5 | Untick it again straight away | It no longer counts |
| 6 | In JellyMold, connect to this server, play an episode, then force-quit the app mid-play. Wait ten minutes | The session ends as *idle*, at the position you were at — not the minutes later Jellyfin would guess |
| 7 | Play a few songs, skipping one after ten seconds | The skipped one is not a listen; the others are |
| 7 | Settings page → untick yourself under *Who to record*, save, play something, tick yourself again | Nothing recorded while unticked |
| 8 | Settings page → **Back up now** | A backup listed with today's date |
| 9 | Settings page → **Export as CSV** for yourself | A file that opens in Numbers, one row per viewing |
| 10 | Move a film you have played out of its library folder (to another folder — **not** Jellyfin's Delete, which deletes the file), then scan the library. Move it back afterwards | Its history stays, marked as no longer in the library; after moving it back and scanning, the film carries on from its history |

Report anything that reads wrongly on the settings page as well as anything that counts wrongly.

## Phase 2 — 2026-10-30

Imports. On the local server, where `jon`'s baseline has already been taken (16 watched items).

| # | Do this | Expect |
|---|---|---|
| 1 | Settings page → *Past history* → *Imports so far* | Jellyfin's watch state imported for `claude` and `jon` |
| 2 | Export your Letterboxd diary (letterboxd.com → Settings → Data → Export), choose it under *Import for: jon*, *From: Letterboxd*, **Show what it would add** | A count of what it would add, what is not in this library, and a sample of rows with what will happen to each. Nothing added yet |
| 3 | **Import these** | The list shows it imported; the figures at the top of the page go up |
| 4 | Do step 2 again with the same file | *Already imported* for every row; nothing to add |
| 5 | **Undo** it in the list, and confirm | Its entries stop counting; the figures go back; the list says *undone* (Undo did nothing before 2026-11-14) |
| 6 | If you have a Trakt export, the same with *From: Trakt export* | As above; films and episodes matched by their ids |
| 7 | Read the page's wording throughout the section | Plain, and accurate to what happened |

Playback Reporting has been checked on the Docker 10.10.7 server with a real database. It is not on the local server.

## Phase 3 — 2026-10-30

On the local server unless it says otherwise. Most of Phase 3 is for the app to use; these are what a person can see.

| # | Do this | Expect |
|---|---|---|
| 1 | Settings page → *Helping Jellyfin* | Two switches, both off (on by default since 2026-11-14). The first says it is not needed on this server (Jellyfin 12 fixed it) |
| 2 | Switch on *Prepare subtitles ahead of time*, save; Dashboard → Scheduled Tasks → *JellyMold Companion* → **Prepare subtitles** → run | It finishes; a film with embedded subtitles added in the last week shows its subtitles at once when first chosen |
| 3 | In the web client, open an episode JellyMold has learned an intro for (once the app posts them) | A **Skip Intro** button in the web client too |
| 4 | Read the two switches' descriptions | Plain, and accurate about what each changes |

The resume-point fix needs Jellyfin 10.10, so it is checked on the Docker server. JRDisk has been on Jellyfin 12 since
before 2026-11-30, where Jellyfin fixed it upstream.

## Black bars — 2026-11-07

On the local server. The plugin measures; the app reads what it measured once its own session has built that.

| # | Do this | Expect |
|---|---|---|
| 1 | Settings page → *Helping Jellyfin* | A third switch, *Measure black bars*, on, with how many files have been measured and how many have bars |
| 2 | Dashboard → Scheduled Tasks → *JellyMold Companion* → **Measure black bars** → run | It finishes; the count on the settings page goes up |
| 3 | Once the app reads it: play a widescreen Blu-ray remux for the first time on a device (*Companion (2025)* on JRDisk) | It opens with no black bars and no resize |
| 4 | The same with a film that opens out for IMAX scenes, if you have one | The IMAX scenes fill the screen; nothing is cut off |
| 5 | A 4K HDR film, and one in Dolby Vision if you have one | Cropped like the others. If not, the log line *measured …* says what was found |
| 6 | Read the switch's description | Plain, and accurate about what it does and costs |

Rows 3 to 5 need JRDisk's films, so they wait for your say-so.

## Black bars by vote (method 2) — 2026-12-16

On JRDisk, once 0.19.0 is installed. Every file is measured again, at night or when the task is run by hand. Released
in 0.19.0; checked on the local server and against made-up files with known bars, never on JRDisk's own.

| # | Do this | Expect |
|---|---|---|
| 1 | Dashboard → Scheduled Tasks → *JellyMold Companion* → **Measure black bars** → run, and let it finish | Jellyfin's log has a *measured …* line per file, each saying how it was decided (*7 of 8 points agree, after one round*) |
| 2 | Play Yellowjackets S03E08 *A Normal, Boring Life* | No black band above and below the picture (it was 2.18:1 before; the episode is 2.4:1) |
| 3 | Play *Companion (2025)* | Still cropped as before |
| 4 | A film that opens out for IMAX scenes, if you have one | The IMAX scenes fill the screen; nothing is cut off |

## Stats on the web — 2026-11-14

On the local server, in a browser. The checks have covered signing in and out, the picker, the menu link and
both layouts on the 10.10 test server; these need a person and a real library.

| # | Do this | Expect |
|---|---|---|
| 1 | Settings page → *Stats on the web* → open the address | The page, signed in as you with no form: the *Watched* card, streaks, films, series, recently watched and each year, with your real figures |
| 2 | Compare it with the app's stats screen for this server | The same figures where the app shows only this server; where the app combines servers, the page has less |
| 3 | *More* under Films, and under Series; try each order | Every film or series, in that order, headed with how many |
| 4 | Click a film, a series and a recently watched row | Each opens its page in Jellyfin's web client |
| 5 | As an admin, choose someone else from the menu at the top | Their stats, headed *Stats for* their name |
| 6 | In a private window, open the address | Its own sign-in form. Sign in with an ordinary account: their stats, no menu, and *Sign out* |
| 7 | Open the page on a phone, in light and dark | It fits the width, in the app's colours |
| 8 | Dashboard menu → *Plugins* → *JellyMold Stats* | The stats page inside the dashboard, signed in, in the dashboard's theme, with one scroll bar (the dashboard's). *More*, then back, returns to where you were; a row opens the item in the dashboard |
| 9 | In a private window, the stats page's sign-in form | It says plainly to use the Jellyfin username and password |
| 10 | The banner at the top of the page, wide and on a phone | The app's icon, its line and *Get the app*, which opens the App Store. On a phone the button sits under the text. The cross hides it, and it stays hidden after a reload |
| 11 | As an admin, the menu of whose stats | Every account on the server, you first; someone who has watched nothing here shows *Nothing watched here yet* |
| 12 | After installing or updating, open Jellyfin in a browser as an ordinary account (a hard reload the first time) | *JellyMold Stats* in the side menu, opening their stats in a new tab, with nothing turned on. Settings page → *Remove the link from everyone's menu* takes it away at the next reload |

## Ratings — 2026-11-19

Checked by script on both test servers: no key offers nothing; a wrong key is refused and offers nothing; the real key
is accepted and `/Info` lists `ratings`; the nightly task fetched every identified title (1 request on the local server,
2 on the 10.10 one); an app's ask is answered within six seconds; the key is in no log. These need a person.

| # | Do this | Expect |
|---|---|---|
| 1 | Settings page → *Ratings* | The key field (hidden as you type), *Fetch ratings* on, and a line saying the key is accepted, how many titles have ratings and the requests used today |
| 2 | Clear the key, save | The line says *No key yet*; the app stops offering the extra sources at its next launch |
| 3 | Paste the key with a character missing, save | *MDBList did not accept this key* |
| 4 | Read the field's description | Plain, and accurate about what it sends and what it costs |
| 5 | On JRDisk, once released and with your say-so: enter the key, run *Fetch ratings* | A real library fetched in a handful of requests; the log line says how many titles had no id |

## Subtitles in CarPlay — 2026-11-19

Checked by script on both test servers, asking with the address alone as a car does (Planet Earth's English ASS track
on the local 12.1 server; the test film's SRT track on the 10.10 one, as its ordinary account, and again behind a base
URL): `/Info` lists `hlsSubtitles`; the master is Jellyfin's own line for line but for its addresses; its subtitle
addresses reach the plugin's playlist of 6-second pieces, each opening `MPEGTS:0` for fMP4 (and `900000` for MPEG-TS),
with the same cues at the same times as Jellyfin's own pieces; its video line still fetches Jellyfin's own `main.m3u8`;
no token, or a wrong one, is refused; an item the account cannot see is refused, as Jellyfin refuses its own subtitle
playlist. These need a person and the app.

| # | Do this | Expect |
|---|---|---|
| 1 | Once the app uses it: in the CarPlay Simulator, play an episode or film with text subtitles on the local server | Lines appear as they are spoken, from the first one, with no relay running on the phone |
| 2 | Scrub forward, then back | Lines catch up within a few seconds each time |
| 3 | The same through HomeView, or AirPlay to an Apple TV | The same |
| 4 | A film whose subtitles are a `.srt` file beside it, not inside it | The same |
| 5 | On JRDisk, once released and with your say-so | The same (JRDisk is on Jellyfin 12 now, by 2026-11-30) |
| 6 | On a 10.10 server (the Docker one; JRDisk has moved to 12): resume a film halfway through in the CarPlay Simulator | Lines appear on time from the resume, not minutes late or never (design §19 #20) |
| 7 | Then jump well ahead, and back to before where you resumed | Lines on time again within a few seconds each time |

Checked by script on 2026-11-19 on the 10.10.7 Docker server (a 10-minute test film with an SRT beside it, transcoded
and remuxed, fMP4 and MPEG-TS): after a resume at 5:06 and jumps to 7:30 and back to 1:39, each piece's timing line
matched where Jellyfin's video job really began, from its init piece, including when the subtitles were asked for before
the video. Not checked on the 12.1 server, whose build is unchanged but for the play session in the addresses.

## Updates that finish themselves — 2026-11-19

Checked on the Docker 10.10.7 server and the local 12.1 server with test builds 0.7.1, 0.7.2 and 0.7.3 served from a
test repository on the Mac, Jellyfin's own *Update Plugins* task installing each, and the quiet hours set to start a few
minutes earlier: with 0.7.1 running and 0.7.2 waiting, the plugin restarted Jellyfin three minutes after it started, and
it came back running 0.7.2 with nothing waiting, the restart in the activity log (10.10) and written down so it is not
repeated. With Playback Reporting installed (10.10), 0.7.3 waited and the server was left alone, `/Info` saying why, and
the settings page's notice said to restart Jellyfin where it runs. These need a person, or a real night.

| # | Do this | Expect |
|---|---|---|
| 1 | Open the plugin's settings page while a new version is waiting | At the top: which version is waiting, and when the plugin will restart Jellyfin for it, in your own time |
| 2 | The same with Playback Reporting installed | It says to restart Jellyfin where it runs, and why; the *Updates* section says the same |
| 3 | Leave a film paused on the server through the quiet hours | No restart that night; it restarts the next night once nothing is playing |
| 4 | After a restart, open Dashboard → Activity | *JellyMold Companion restarted Jellyfin to finish updating to …*, at a time in the quiet hours |
| 5 | Change the time to 23:30, save, and reopen the page | The time is kept, and the notice says 23:30 on the server's clock in your own time |
| 6 | On the local 12.1 server, a real release once it is out | The restart happens at 04:00 and the new version is running in the morning |
| 7 | On JRDisk, which has Playback Reporting | No restart; the settings page says a version is waiting, and Package Center's Stop and Run finishes it |

## New episodes, for JellyMold's notifications — 2026-11-27

Checked on the Docker 10.10.7 server against a stand-in relay on the Mac (`NotificationRelay`), with episode files
copied into the test show and a new show, and a library scan: one new episode reached it about 90 seconds after the scan
(an instance made, the wanted shows asked for, then the episode, with the show's TMDB id); two episodes added in one
scan went as one request, in order; after the stand-in forgot the instance, the plugin got a 401, made a new one and
carried on; a show not on the wanted list sent nothing; the instance file is the server account's alone, and its secret
is in neither Jellyfin's log nor the plugin's settings; switching the setting off took `episodeNotifications` out of
`/Info`. Against the real relay (with the maintainer's go-ahead): the 10.10 server made its instance and asked for the
wanted shows by itself after a new episode, and a batch posted with that instance was answered `{"sent":0,"failed":0}`
(no phone follows a show yet); a wrong secret got a 401. On the local 12.1 server the plugin starts with it, but no
episode was added there (its library is the maintainer's own). These need a person and the app.

| # | Do this | Expect |
|---|---|---|
| 1 | In the app, on a server running 0.9.0, open the Seerr notification settings | *Each episode* is on offer, not greyed out |
| 2 | Request a show through Seerr in the app with *Each episode* on, then add one new episode of it to the library | One notification about a minute and a half after the scan: the show's name, and *Season n, episode m* with its title |
| 3 | Add a whole season at once | One notification for the season, not one per episode |
| 4 | Add an episode of a show nobody requested | No notification, and nothing about it in the relay's log |
| 5 | Switch *Tell JellyMold apps about new episodes* off | The app greys *Each episode* out again; new episodes send nothing |
| 6 | Read the setting's description on the settings page | Plain, and accurate about what is sent |
| 7 | On JRDisk, once released and with your say-so | The same as 2 |


## Downloads counted — 2026-11-28

Checked on the Mac with the Worker running locally (`wrangler dev`): its 11 tests pass; a zip's address answers a 302 to
the same zip on GitHub, and anything else a 404 that sends nobody anywhere; every one of the 16 versions in the
manifest leads back to its own zip. The Docker 10.10.7 server, given a test repository whose zips went through the local
Worker, installed 10.0.9.0 from it ("Plugin updated", the MD5 checked as usual), and its request named it
`Jellyfin-Server/10.10.7`; the local 12.1 server's catalog request named it `Jellyfin-Server/12.1.0`.
`check-release.sh` found both 0.9.0 zips through the local Worker with matching MD5s, and said plainly when a release
was not in the manifest yet. `package.sh` stopped while the Worker was not deployed. Deployed the same day (with the
maintainer's go-ahead): the packaging check passes, a zip's address leads through to GitHub, anything else is a 404,
and one download marked as the release check was sent. Three GitHub downloads of 0.9.0 on 2026-11-28 were these checks:
two of the 10.10 zip, one of the 12. Read back the same day through a read-only token (Account Analytics: Read, the
account from Wrangler's sign-in): the one download recorded was that check, as 0.9.0, the 12 build, *something else*
(curl), marked as a check; `downloads.py` left it out of its table. Not yet seen: a download by a real server.

| # | Do this | Expect |
|---|---|---|
| 1 | The next release, then `tools/check-release.sh` | Both zips download through the Worker with matching MD5s |
| 2 | The day after the next release, `op run --env-file=.env.op -- tools/downloads.py` | The Docker server's update as a Jellyfin 10.10.7 download; the release check not in the table |
| 3 | Once the local 12.1 server has updated | A download by Jellyfin 12.1.x, not *something else* |
| 4 | Open the Worker in the Cloudflare dashboard | No logs kept; requests and errors are counts only |

## Ratings and short reviews — 2026-11-30

Checked with `tools/review-check.py` on both test servers (the Docker 10.10.7 server with the admin and the ordinary
viewer, the local 12.1 server as `claude`): a film, an episode and a series rated, each answered with what it was; an
older rating from an "offline" device leaving the newer; a season, a rating of 11, no rating, 281 characters, a time a
day ahead and an unknown item all refused; 280 emoji with skin tones accepted; the change feed with every review, then
the deletion as a marker with its rating and words gone; deleting twice harmless; the export's JSON and CSV carrying
them; the viewer unable to read the admin's reviews, the admin able to read the viewer's; `/Info` listing `reviews` and
`You.Trakt` as not installed. Both databases moved to schema 6 with a backup first. Then, with your go-ahead, Jellyfin's
Trakt plugin (version 33, from Jellyfin's catalog) was installed on the local 12.1 server and **left installed**:
`You.Trakt` said installed and not linked for `claude`, both with no Trakt entry and with an entry for `claude` that has no
token (added for the test, then the Trakt plugin's settings put back as they were); its rate call answered 401 unsigned,
as the app's check expects; nothing in the log. Not checked: an account really linked to Trakt, and the app, whose
session has built against this.

| # | Do this | Expect |
|---|---|---|
| 1 | Once the app keeps ratings on the server: rate a film from its page in JellyMold on the local server, with a few words | `/JellyMold/v1/Reviews` in a browser signed in as the same person shows the rating, the words and the film's title |
| 2 | Put the iPhone in flight mode and rate the film there; then rate it differently on the iPad; then bring the iPhone back online | The iPad's rating, made later, stands on both devices |
| 3 | Delete a rating on one device | Gone from the other once it syncs; `/JellyMold/v1/Items/{id}/Review` answers 404 |
| 4 | Settings page → **Export as CSV** for yourself, open it in Numbers | Your ratings after your viewings, as rows of *Review*, with stars out of five and your words; words with a comma or a line break stay in one cell |
| 5 | Move a film you rated out of its library folder and scan (as Phase 1 #10), then look at your ratings in the app | The rating is still there with its title, marked as no longer in the library. Move the film back afterwards |
| 6 | The Trakt plugin is installed on the local server (2026-11-30). On its settings page (Dashboard → Plugins → Trakt), choose `jon` and link your Trakt account, then open `/JellyMold/v1/Info` signed in as `jon`, and as `claude` | `You.Trakt.Linked` is `true` for `jon` and still `false` for `claude`; no warning from JellyMold Companion about Trakt in the server's log, and no token anywhere in it |
| 7 | Disable the Trakt plugin (Dashboard → Plugins → Trakt → Disable) and restart; open `/Info` | `Installed: false`. Enable it again afterwards |
| 8 | With your say-so, the same as 6 on the Docker 10.10.7 server, with Trakt version 26 | The same |
| 9 | In the app, with *Send ratings to Trakt* on, rate an episode | It appears in your ratings on trakt.tv (the app sends it, through the Trakt plugin) |
| 10 | On JRDisk (Jellyfin 12, with the Trakt plugin and an account linked to it), once it runs 12.0.10.0: open the app's *Your ratings* settings, or `/JellyMold/v1/Info` in a browser signed in as the linked account | *Keep ratings on JRDisk* can be switched on; `You.Trakt` is `Installed: true, Linked: true` — the first linked account seen |
| 11 | Once 0.10.1 is installed: in the app, write a review of about 600 characters with a blank line in it, and save | It reaches the server whole, as one paragraph (`/JellyMold/v1/Items/{id}/Review` shows it); a 0.10.0 server answers it with a 400 instead, in the app's log |

## A person's record from other servers — 2026-11-30

Checked with `tools/elsewhere-check.py` on both test servers (the Docker 10.10.7 server with the admin and the ordinary
viewer, the local 12.1 server as `claude`, where no film with provider ids is visible to `claude`, so an episode stood in
for the library's copy): ratings of a made-up film never here kept as from another server, and of a library item kept
under its copy and found by `GET`; the same film described with other ids the same review; an older rating losing;
deleting by title; a season and a rating of 11 refused; viewings of the made-up film, of a library episode (matched by
its series' ids and numbers) and a tick with no date added, sent again unchanged, a change updating; the change feed
with `Source: other-server`, the server's name and the entry's id; the made-up film counted in the person's films; this
server's own id refused; taking them back, and the feed and the films dropping them. Both databases moved to schema 7
with a backup first; `review-check.py` and, on 10.10, `live-check.py` still pass. The made-up film, *Nowhere Near
(Companion check)*, stays in both databases as a title from elsewhere, with its viewings taken back and its ratings
deleted. Not checked: the app, whose session builds against this, and a real second server.

| # | Do this | Expect |
|---|---|---|
| 1 | Once the app sends them: sign in to a second server in JellyMold, watch a film there that the local server does not have, then open `/JellyMold/Stats` on the local server | The film is in your films, marked *Watched on another server*, and counts in your totals |
| 2 | Watch an episode on the second server of a series the local server also has | On the local server it is the local copy's: its page in the stats page links to it, and the series' count of episodes watched includes it |
| 3 | Sign out of the second server in the app | What you watched and rated there stays on the local server |
| 4 | Rate on the second server a film the local server lacks; later add that film to the local server's library and scan; open the film in JellyMold on the local server | Your rating is there already. Rate it again: `/JellyMold/v1/Reviews` shows the one review, now under the local copy's id |
| 5 | Settings page → **Export as CSV** | Rows from the other server have its name in the last column, `server` |
| 6 | On the second server, tick something watched that you never played; once the app sends it, look at the local server's stats by year | It counts as watched, and in no year |


## Settings on Jellyfin 12 — 2026-12-01

On Jellyfin 12 the plugin's *Settings* button opened JellyMold Stats: Jellyfin 12's dashboard opens the first of a
plugin's pages that is in its menu, and only the stats page was. The settings page is now in the menu too, first.
Checked on both test servers through `/web/ConfigurationPages`: both pages in the menu, settings first, and Jellyfin 12's
own rule (read from its web client) choosing the settings page. Not yet seen in a signed-in dashboard. Jellyfin 12's menu
keys each plugin item by the plugin's id, so this plugin's two items share one: worth watching that both stay.

| # | Do this | Expect |
|---|---|---|
| 1 | Jellyfin 12: Dashboard → *Plugins* → JellyMold Companion → *Settings* | The settings page, not the stats page |
| 2 | Jellyfin 12: the dashboard's side menu | *JellyMold Companion* (a cog) above *JellyMold Stats*; each opens its own page, and both stay after going back and forth |
| 3 | Jellyfin 10.10: the same two | Settings opens the settings page; both items in the side menu, with folder icons |

## A whole season says so — 2026-12-01

Each notice of new episodes now says how long each of its seasons is (`seasons`, design §19 decision 26), from TMDB
through Jellyfin's own TMDb client. Checked on both test servers against a stand-in relay on the Mac, with a made-up
*Yellowjackets (2021)* folder of tiny files that Jellyfin matched to TMDB 117488, and each notice put through the
relay's own `seasonLengths` and `episodesLine`, copied out of the app repository: on the Docker 10.10.7 server, season 1
as nine files with the pilot a double episode (`S01E01-E02`) went as ten episodes with `seasons` `[{1, 10}]` — *Season 1
is ready to watch, all 10 episodes* — and three episodes of season 2 as *Episodes 1 to 3 of 9 in season 2*; on the
local 12.1 server, in a library added for the test and removed after it, seasons 1 and 2 in one scan went as one
notice, *Seasons 1 and 2 are ready to watch, all 19 episodes*; on both, two episodes of season 3 as *Episodes 1 to 2 of
10 in season 3*. No warning about the TMDb client on either. The arguments were also checked against both versions' own
`MediaBrowser.Providers.dll` and `TMDbLib.dll`. Not checked: a real phone, the live relay (which ignores `seasons` until
it is deployed), TMDB unreachable or slow (tested in the core library only), a series in another display order, and
missing-episode placeholders on a real server (none of the test servers has a plugin that makes them).

| # | Do this | Expect |
|---|---|---|
| 1 | Once the relay is deployed: with *Each episode* on for a show in the app, add a whole season of it to the library | One notification: *Season n is ready to watch, all m episodes* |
| 2 | Add the first few episodes of a season that has more | *Episodes 1 to 3 of 10 in season n*, the length being the season's |
| 3 | Add one episode | As before: *Season n, episode m*, with its title |
| 4 | Add a season of a show whose files number it differently from TMDB (more episodes than TMDB lists) | No length: *Episodes 1 to 12 of season n*, never a wrong "all" |
| 5 | Dashboard → Logs, after a notice | *told JellyMold apps about … (season n has m)*, and no warning about Jellyfin's TMDb client |

## Learned segments that cannot be right, and seasons rated — 2026-12-02

Checked: 394 unit tests (the rule with the app's own cases; a bad segment refusing only itself; the cleanup removing
the bad ones once and nothing else; a season by id, by title found by its show and number, kept when not here, moved onto
the library's copy, in the feed, counting nothing as watched; and the first sync's burst, 90 season ratings days old by id
and by title in one batch, the latest of each winning).

**The cleanup, on the Docker 10.10.7 server, as JRDisk will meet it.** With 0.12.0 still installed, six learned segments
were sent and kept, and Jellyfin served four of them to every app: an intro and credits on each episode of *Clock Show*
(`tools/make-test-media.sh`, a chapter every two minutes; Jellyfin's metadata renamed it *The 11 O'Clock Show*), a
four-minute intro on a ten-minute film, a 30-second intro on a *Test Show* episode and a recap on *Clock Show*. Then the new
build: half a minute after the start the log named the four bad ones (*the file is chaptered by the clock* three times,
*longer than a title sequence runs* once) and *Checked the learned intros and credits of 4 items once: removed 4 from 3
items*; Jellyfin's own segments for those items were gone too, the recap and the short intro kept in both. Restarted again,
no cleanup line: it ran once.

**The checks, on the Docker 10.10.7 server** (admin and viewer): `tools/segment-check.py --write` (a long intro and a
grid's intro and credits refused, the grid's recap kept, a good one kept beside a refused one and reaching Jellyfin, deleted
from both, a chapter-named long intro kept), `tools/review-check.py` (a season by id with its show and number, by title
found by its show and number, a season nowhere here kept and deleted, the summary unchanged by rating),
`tools/elsewhere-check.py` and `tools/live-check.py`, all passing. `live-check.py` needed two fixes for a server it had run on
before (it read an earlier run's entry for the same film, and expected the viewer to have no history at all).
**On the local 12.1 server** the cleanup ran once at start with nothing to remove (*Checked the learned intros and
credits of 0 items once*), and `tools/review-check.py` (the season checks as above), `tools/segment-check.py` (a long intro
refused, nothing kept) and `tools/elsewhere-check.py` all pass. Its own library has no chapters at all (Jellyfin's `Chapters`
table is empty), so for the chapter-grid refusal, the one part read through a different Jellyfin interface on 12
(`IChapterManager`), a temporary TV library holding only a copy of *Clock Show* was added (2026-12-03, with the
maintainer's OK): Jellyfin 12 read both episodes' chapters (0, 120, 240, 360, 480 s), `tools/segment-check.py` saw a
learned intro and credits on them refused as `chapterGrid`, and the library was removed again, leaving *Minecraft
videos*, *Movies* and *TV Shows* as they were and no plugin warnings in the log.

**On JRDisk (Jellyfin 12.4.0), 2026-12-03, with the maintainer's OK to read its log.** It installed 12.0.13.0 from the
catalog at 10:16 and restarted; 30 s later the cleanup removed four learned intros, *Yellowjackets* S1E1–4, each ten
minutes long (601.8–1202.3 s on S1E1), and logged *Checked the learned intros and credits of 4 items once: removed 4
from 4 items*, with no plugin warnings. Jellyfin holds no segments for those four episodes now. **All four went as
`tooLong`, not `chapterGrid`**: the real files have eight chapters, five of about ten minutes and then two short ones
(about 5 minutes and 1 minute) before the last, so only 5 of the 7 inner lengths sit near the median, 71%, under the
rule's 75%. The app's own `isChapterGrid` gives the same answer (the rule is the same, by design); its *Yellowjackets*
test case has six chapters, all ten minutes, and so does not show this. Told to the app's session; any change to the rule
is made in both.

| # | Do this | Expect |
|---|---|---|
| 1 | ✅ 2026-12-03 (see above; removed as too long, not as a chapter grid). After JRDisk updates itself to 0.13.0 (and restarts): Dashboard → Logs, the log of that start | *Removed a learned Intro that cannot be right (…) from …* for *Yellowjackets* S1E1, 601–1202 s, a line for each other one, then *Checked the learned intros and credits of n items once: removed m* |
| 2 | Play *Yellowjackets* S1E1 in Jellyfin's web client, past ten minutes | No *Skip Intro* at 10:01 |
| 3 | Restart Jellyfin again; Dashboard → Logs | No *Checked the learned intros* line: it ran once |
| 4 | In JellyMold, open a show's season and rate it from the rating sheet's *Season* tab | The tab is there; `/JellyMold/v1/Reviews` in a browser signed in as you shows it with `"Type": "Season"`, the show's name and the season's number |
| 5 | Rate Specials the same way | Kept as season 0, *Specials* |
| 6 | Look at JellyMold's statistics and the web stats page before and after rating a season | The same figures: a season rated is not a season watched |

## Titles outside the library — 2026-12-08

Films and shows the server does not have, found on TMDB through the server's own TMDb provider, so JellyMold can offer a
title watched elsewhere for rating without Seerr (design §19, decision 29). Not released yet: 0.14.0 is provisional.

Checked: unit tests for the term, types and limit, the order (interleaved, an exact name first), each title once, results
without a TMDb id left out, dates turned back into the day TMDB gave, a failure of either kind a failure of the whole
search, and seasons numbered from 1 without specials. On the Docker 10.10.7 server as `viewer` (no admin rights) and on the
local 12.1 server as `claude` (it has no ordinary account), by hand: `/Info` lists `titleSearch`; *farscape* answers the
show first; *the matrix* with `Types=Movie` films only; *Game of Thrones* (TMDb 1399) eight seasons, the last of six
episodes; a one-letter term and `Types=Episode` 400; an unknown show 404. On the 12.1 server, whose clock is Eastern, Jellyfin's
own *Identify* search dates *Farscape* `1999-03-19T05:00:00Z` and the plugin `1999-03-19T00:00:00Z`, the day TMDB gives.
With TMDB blocked inside the 10.10.7 container (its `/etc/hosts`, then a restart, which also undid it), both endpoints
answered 503 and the log said *HttpRequestException*. Not tried on 12.1, which would mean cutting the Mac off.

| # | Do this | Expect |
|---|---|---|
| 1 | In JellyMold, signed in to a server with this build and **no Seerr connected**, rate a film you watched elsewhere: search for it by name | The film is found, with its poster and year |
| 2 | The same for a show, then pick a season to rate | The show's seasons, numbered from 1 with no *Specials*, each with its episode count |
| 3 | The same, signed in as someone who is not an admin | The same results |
| 4 | On a server whose clock is east of Greenwich, if one is to hand, search for a film TMDB dates 1 January | The year and date the film's TMDB page gives, not the day before |
| 5 | With the server cut off from the internet (unplug it, or a firewall rule), search again for something not searched in the last hour | JellyMold says the search could not be made, not that nothing was found |


## Letterboxd ratings and reviews — 2026-12-09

The Letterboxd import takes the whole export zip, and brings in each film's rating and newest review as the person's own
review, beside the history (design §19, decision 31). Not released yet.

Checked: unit tests for reading the zip (its top files only) and each CSV by its columns, stars as half stars × 2,
Letterboxd's formatting tags taken out, `ratings.csv` alone adding no history, the watched list adding only films the
diary never logged, each film's current rating with its newest words, no rating dated after now, TMDB's answer picked by
title and year, a film found on TMDB matched to the library under another title, preview, commit, a newer rating here
staying, importing twice, half a star, undo sparing a rating made since, importing again after an undo, the person's own
deletion staying, and a review sent back cut to 700 keeping its whole words — the last four each shown to fail with its
rule taken out. On the Docker 10.10.7 server for `viewer` and on the local 12.1 server for `claude`, through the API, a
made-up export (the server's own films, *Stalker*, *Wings of Desire* with no stars, and a title TMDB does not have): the
counts, TMDB finding two of three through each server's own provider, a 1,299-character review kept whole, the cut-short
copy, undo, and importing again. Not checked: a real Letterboxd export — the column names come from memory, not a file —
and the settings page itself, in a signed-in dashboard.

| # | Do this | Expect |
|---|---|---|
| 1 | Export your Letterboxd data (letterboxd.com › Settings › Data › Export). On the local test server's plugin settings page, *Import for: jon*, *From: Letterboxd export*, choose the zip, **Show what it would add** | A count of history and of ratings, a note on how many films were looked up on TMDB, and a list of films with their stars and the start of their words. If it says the file does not look like Letterboxd's, tell Claude the first line of `ratings.csv` and `reviews.csv` |
| 2 | If the preview mentions reviews with no stars, press **Bring in the … reviews with no stars at half a star** | The preview again, those reviews now at half a star; the button now offers to leave them out |
| 3 | **Import these**, then in JellyMold open a film you wrote a long review of on Letterboxd | Its stars, and its words with no stray tags such as `<i>` or `&amp;` |
| 4 | The same film, once JellyMold has its change for long reviews | The first 700 characters of the review; rating it again in JellyMold works as before |
| 5 | In *Imports so far*, **Undo** the Letterboxd import | Its ratings go from JellyMold; a film you have rated in JellyMold since keeps your rating |

## Periods, sharing, a calendar and a chart on the web — 2026-12-10

The stats page on the web gains JellyMold's periods, its share card, and its watch history's calendar and chart
(design §19, decision 32). Not released yet.

Checked: unit tests for a month counting only its viewings, a series keeping its whole progress in a month, a film
finished just after midnight on the 1st being the new month's, a month's streaks, undated ticks in all time only, the
Films and Series lists taking the period, and a day holding each title once on its 04:00 day — the progress and streak
rules each shown to fail with their rule taken out. Through the API on the local 12.1 server and the Docker 10.10.7
server: periods, `Days`, and a 400 for a period or day the wrong way round. In Google Chrome on the local 12.1 server,
as `jon`: each period, the share sheet and its switches, the calendar (November's posters, a day's list), the chart (its
bubble), both pictures to share, the page inside the dashboard in its dark theme (the share sheet placed under the
dashboard's bar), and a phone's width. The share card's ratings, with `claude` given three films, two episodes and four
ratings for the purpose (taken back and deleted afterwards): the average, a season's stars beside its show, crowns. One person at a time: with `jon`'s
answers held back two seconds, asking for a new period and then choosing `claude` leaves `claude`'s page showing, where
without the check `jon`'s was drawn over it. Not
checked: Safari, the share sheet's Share and Copy themselves (nothing was sent anywhere), Save image (nothing was
downloaded), and a long history such as JRDisk's.

| # | Do this | Expect |
|---|---|---|
| 1 | On the local test server, open `http://localhost:8096/JellyMold/Stats` in Safari, choose **This month**, **This year** and **All time** | The card's title says the period ("Watched this month"); the figures, movies, shows and recently watched change with it; a month with nothing in it says "No media watched in December so far." |
| 2 | **Share** | The card for the period, with switches for Ratings, Top shows, Latest movies and Streaks; one with nothing to add greyed with the reason. Changing the period there changes the page beneath too |
| 3 | **Share** in the sheet, and send the picture to yourself in Messages | The picture arrives whole, 1,200 pixels wide, with the line "December 2026 on JellyMold: …" where Messages takes text |
| 4 | **Save image** | A PNG in Downloads named for the period ("JellyMold December 2026.png") |
| 5 | **Full watch history** under *Recently watched*; step back through the months; tap a day with posters | Each day's posters stacked, two at most, with the number where there are more; the day's list, each row opening the title in Jellyfin |
| 6 | **Chart**, then **Year**; hover over (or tap) a bar | A bar a week; the bubble says how many and which week. In a month, the bubble opens that day's list |
| 7 | **Movies** and **Shows** above the calendar | Only movies, or only episodes, in the calendar, the chart and the summary under them, and "Movies only" or "Shows only" with **Show all** |
| 7a | Under the summary beneath the calendar, switch **Include unfinished** off, then on | Off: the figures fall to what was finished (a film given up on, or started again after finishing it before, no longer counts), and the weekly rate with them; the calendar itself unchanged; **Share**'s picture the same as the card. On: as before. The choice kept after reloading the page |
| 8 | The same page on JRDisk, from another computer on the network (`http://192.168.4.126:8096/JellyMold/Stats`), once a release with this is installed | Everything as above; **Save image** is the only way to share, since the address is plain http |
| 9 | On an iPhone, the same page on the local server's network address | The period and Share on one row; the calendar's days readable; **Save image** the only way to share, since that address is plain http |

## Remote access details for JellyMold — 2026-12-11

`GET /RemoteAccess`, for the app's Remote access page (design §19, decision 33). Released in 0.18.0.

Checked: unit tests for published addresses read as Jellyfin reads them (a startup address replacing them, `all`
replacing the rest, an entry Jellyfin cannot split emptying the list), the LAN networks and their fallback, the address
filter, the networks of the Mac mini, of a NAS sharing its host's network and of a bridged container, bridge names on
Linux, macOS and Windows, Tailscale on Linux, macOS and Windows and carrier-grade NAT that is not Tailscale, MagicDNS
names, and each sign of a container. `tools/remote-access-check.py` on the Docker 10.10.7 server, as `admin` and
`viewer`, with `--write --toggle-remote`: the answer agrees with Jellyfin's network settings before, during and after a
change, and the settings file is the same byte for byte afterwards. The same on the local 12.1 server as `claude`, with
`--write` (not `--toggle-remote`): its Wi-Fi network alone (`192.168.4.0/22`, OrbStack's bridges left out), `InContainer`
false, and the settings as they were afterwards; Jellyfin 12.1 adds `<EnableUPnP>false</EnableUPnP>` to `network.xml`
whenever it saves them, a setting it no longer reads. By hand on the Docker server: `InContainer` true and
the container's own network; with `JELLYFIN_PublishedServerUrl` set, one published address for `all`; with a second
network in `100.64.50.0/24`, that address neither a local network nor Tailscale; with the Mac counted as outside and
remote connections off, 503 with an empty body to signing in and to signed-in requests, and 401 to the plugin's
endpoints with no sign-in. Not checked: a server with Tailscale on it (nothing here runs Tailscale), Podman, LXC,
Kubernetes and Windows.

On JRDisk (Jellyfin 12.4.0, the Synology package), 2026-12-11: row 1 passed, read-only, as an admin. `LocalNetworks`
held `192.168.4.126` on `eth1` and `10.100.0.2` on `tun0`, the NAS's outgoing OpenVPN connection, which the app leaves
out. `InContainer` was false, which is correct for the package. There was no `Tailscale`, though Tailscale is installed:
on DSM 7 it has no interface until its `configure-host` step is run, and it had not been.

| # | Do this | Expect |
|---|---|---|
| 1 | Once a release with this is on JRDisk, run the read-only check against it as an admin (`tools/remote-access-check.py --server http://192.168.4.126:8096`), and compare its answer with Dashboard → Networking | *Allow remote connections* matches `RemoteAccessEnabled`; the published server URIs match `PublishedAddresses`; `LocalNetworks` holds `192.168.4.126`, unless Jellyfin's container is on Docker's own network, when it holds the container's address and `InContainer` is true |
| 2 | In JellyMold, once it reads this, JRDisk's Remote access page signed in as a household member who is not an admin | The same as for an admin |
| 3 | Only if Tailscale's `configure-host` step is ever run on JRDisk (it changes the NAS, so it is the maintainer's call) | `Tailscale.Address` is JRDisk's address in the Tailscale admin console. Without that step 0.18.0 shows none (seen 2026-12-11); for later releases see *Tailscale asked directly* below |
| 4 | With remote connections off on a test server, reach it from JellyMold over Tailscale built in, straight to the server's Tailscale address | JellyMold says remote connections are turned off, not that the server is not answering |
| 5 | In JellyMold, a WireGuard configuration whose `AllowedIPs` leave out the server's network | JellyMold says the configuration does not reach the server's network |

## Tailscale asked directly — 2026-12-11

`GET /RemoteAccess` asks Tailscale for its status through Tailscale's own socket (design §19, decision 34). Released in
0.18.1.

Checked: unit tests for Tailscale's status (connected, not connected, too old to say whether it has an interface, IPv6
only, anything that is not a status), for its answer beside the interfaces, and for asking over a real socket (the
request Tailscale's own tools send, a refusal, a socket nobody listens on, one Jellyfin may not open, no answer in time,
a folder with no socket, and the first Tailscale that answers). On the Docker 10.10.7 server, with a stand-in for
tailscaled at a Synology's socket path: `Tailscale` with the address, the name and `Userspace` true; `Userspace` false
when it says it has an interface; none when it is not signed in, and none when it refuses, with one line in Jellyfin's
log; a Tailscale folder with no socket says nothing, and a socket left behind is logged as `ConnectionRefused`. The read
check passed in each as `admin`, and as `viewer` too with the stand-in answering as a Synology. Not checked: a real Tailscale anywhere, and whether Jellyfin's package
user may reach Tailscale's socket on a Synology.

On JRDisk (Jellyfin 12.4.0, the Synology package, DSM 7), 2026-12-12, with 0.18.1: row 1 passed, read-only, as an admin.
`Tailscale` held the NAS's tailnet address, its MagicDNS name and `Userspace` true, so Jellyfin's package user may read
Tailscale's socket there, and Tailscale runs there with no interface. The address came from Tailscale itself; it was not
compared with the admin console. `LocalNetworks` was unchanged: `eth1` and `tun0`. Row 2 is still to do.

| # | Do this | Expect |
|---|---|---|
| 1 | Once a build with this is on JRDisk, run the read-only check against it as an admin (`tools/remote-access-check.py --server http://192.168.4.126:8096`) | `Tailscale.Address` is JRDisk's address in the Tailscale admin console, `HostName` its MagicDNS name, `Userspace` true. If there is no `Tailscale`, Jellyfin's log has a line *Tailscale's status could not be read at …* saying why |
| 2 | With JellyMold on a phone off Wi-Fi, reach JRDisk over Tailscale, and look at the address Jellyfin records for that phone's session | If it is `127.0.0.1`, Jellyfin sees visitors over Tailscale as coming from the server itself, and remote connections off does not stop them; tell the app's session either way |

## Deleted accounts — 2026-12-16

*Remove a person's history when their account is deleted*, under Keeping, off by default (design §19, decision 35).

Checked: unit tests for removing a person (nothing in any table names them afterwards; everyone else's history, plays,
samples, ratings, quiz scores and documents untouched; skip segments, black-bar reports and household documents kept
without their id; titles only their imports or another server named removed, library titles kept; an import for everyone
committed afterwards cannot bring them back; turning the setting on clears accounts already deleted; a play open when the
account goes is dropped), each made to fail by breaking the part it covers.

On the Docker 10.10.7 server, 2026-12-16, through the API (`/Plugins/…/Configuration`), not the settings page: rows 2 to
4 passed with throwaway accounts that played a film, ticked another, rated one and stored an app document. With it on,
nothing in the database named the account a moment after Jellyfin deleted it, a `user-removed` event without the id was
left, and Jellyfin's log said so; with it off, the history stayed, marked deleted; turning it on cleared it. The nightly
task, with a person written into the history whom Jellyfin never had: kept with the setting off, kept when the setting was
only saved, removed when the task ran with it on. The `admin` and `viewer` accounts' history was the same before and
after each run.

On the local Jellyfin 12.1 server, 2026-12-17, the same way: rows 2 to 4 passed, Jellyfin's log said so, and the three
existing accounts' history was the same before and after. The nightly task's check for missed deletions was tried on
10.10 only; the account list it reads is the one imports already use on 12. Not checked: the settings page itself in a
signed-in dashboard (its script parses).

| # | Do this | Expect |
|---|---|---|
| 1 | On the settings page, tick *Remove a person's history when their account is deleted*, save, and reload the page | Still ticked |
| 2 | On a test server, with it on: make an account, play something as it, rate something, then delete the account in Jellyfin | Jellyfin's log has *Removed what was kept for the deleted account …*; the person is gone from the plugin's history and exports |
| 3 | With it off: delete an account that has played something | Its history stays, marked deleted |
| 4 | Then tick it and save | That account's history goes within a few seconds |

## Plex: a household's history — 2026-12-19

Under Past history on the settings page, *Sign in with Plex* (design §8.7, decision 36).

Checked: unit tests for reading Plex's answers (sign-in codes, servers, accounts, a page of plays, an item's ids from
Plex's `Guid` entries and an older agent's `guid`), matching (films and episodes by their ids; a title deleted from
Plex, which has no key in its history, by title and year or by its show's name and numbers, not when two shows here
share the name), pairing by name, music and unpaired accounts left out and said so, plays after recording began kept
(and another import's not), importing again adding nothing, and Plex's play replacing a file's record of it. Each new
test was made to fail by putting back what it guards against.

A test Plex server in Docker (`tools/docker-plex.sh`, Plex Media Server 1.43.6, linked to a free Plex account made for
this) held plays for three accounts: two played through Plex's own playback reports, and six written into its database,
among them a deleted film, a deleted episode and a music play. Through the API on the Docker 10.10.7 server: sign-in on
Plex's page, the server found through the account and reached from the Jellyfin container, three accounts with their
counts and `viewer` paired by name, a preview of the six films and episodes of the two paired accounts with every note,
nothing written by the preview, the commit, importing again adding nothing, undo, signing out, and nothing read kept
after it; the log said when it signed in and out and named no token or code. Through the settings page on the local
Jellyfin 12.1 server, in Chrome: the same, by hand, from *Sign in with Plex* (the new tab opened) to *Undo* and *Sign
out of Plex*. Signing out, and Jellyfin stopping, ended the sign-in at Plex (logged; Plex's own list of devices was not
looked at).

Found along the way:

- **Plex's history holds plays only.** A title marked as watched by hand in Plex is not in it (`view_type` 1 in Plex's
  database, left out of `/status/sessions/history/all`), so it does not come over.
- **After an update, reload the settings page fully.** Jellyfin's web client keeps the page it loaded before, so an
  open page runs the old version until the browser reloads it.

Not checked: a real household's Plex server and library (how well titles match), an account that owns more than one
server, an account with only servers shared with it, a browser that blocks the new tab, and the hour unused.

| # | Do this | Expect |
|---|---|---|
| 1 | On the settings page, under Plex, click *Sign in with Plex*, and allow JellyMold Companion on Plex's page | The page says *Signed in with Plex*, reads the server, and lists its Plex accounts that have played films or episodes |
| 2 | Match each Plex account to a person here, and click *Show what it would add* | A preview with the plays read, and notes on anything left out (music, accounts left out, titles no longer on Plex) |
| 3 | Click *Import these* | *Plex for everyone* under Imports so far; the people's stats include the plays |
| 4 | *Undo* it | Its entries stop counting |
| 5 | *Sign out of Plex*, then look at the Plex account's authorised devices on plex.tv | *JellyMold Companion* is no longer listed |
| 6 | Sign in with an account that owns no server, only shared ones | It says the account owns no Plex server, and to sign in as the owner |
