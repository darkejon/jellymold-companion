# JellyMold Companion

A Jellyfin server plugin that keeps a permanent record of everything each person watches and listens to on your
server — whichever app they use — and lets each person read their own history from an app.

- **Every playback, per person**, admin or not: films, episodes, other videos, music and audiobooks.
- **Actual time, not clock time.** Pauses, seeks, buffering and an app that vanished mid-episode add nothing.
- **Watched at 90%** (your server's own resume setting), and watching again counts again.
- **Kept for good.** History survives the media being deleted from your library, plugin updates (the database is
  only ever added to), and a damaged disk (nightly backups). The plugin never deletes history, unless you turn on
  removing a deleted account's (a setting under Keeping, off by default, for servers where accounts come and go). You
  can export it.
- **Private by default.** Each person sees only their own history; admins can see everyone's. The one thing sent off
  the server unasked is for JellyMold's notifications: when an episode arrives of a show somebody requested through
  Seerr and asked JellyMold to tell them about, the show's name and ids, the episode's season, number, title and id, and
  how many episodes that season has (looked up on TMDB through Jellyfin's own TMDb client, as Jellyfin looks up the
  show) go to JellyMold's notification service. Nothing else in the library leaves the server; a switch on the settings
  page turns it off.
- **Your own ratings and reviews.** What each person rates in JellyMold — half stars out of five, with a few words if
  they like — is kept on your server, private to them and in their export, whatever device they use next.
- **Your whole record, wherever you watched.** Someone who also watches on a friend's server can keep what they rate
  and watch there on this one, sent by JellyMold: matched to this library's copies where it has them, counted in their
  stats, and still there after they are signed out of the other server.
- **Ratings from other sites**, optional: with your own free MDBList API key, IMDb, Rotten Tomatoes, Metacritic,
  Letterboxd and more for each film and series, so JellyMold can show the one each person prefers. Only the titles'
  ids are sent to MDBList, never who watches what.
- **Subtitles on time in CarPlay and HomeView**, where Jellyfin's own show about ten seconds late: JellyMold plays
  Jellyfin's stream with the plugin's subtitles, timed right. Nothing to set up.
- **Moving over from Plex.** The owner of a Plex server can bring in everyone's watch history from it, on the settings
  page: sign in with Plex, match each Plex account to a person here, and import. The plugin reads the plays from your
  own Plex server and keeps them here; the Plex sign-in is kept in memory only, never written down, and ends after an
  hour unused. Nothing is sent to Plex but the requests that read it.
- **Stats in any browser.** Each person can see their stats at `http://<your server>/JellyMold/Stats`, laid out as
  JellyMold shows them: totals, streaks, films, series, recently watched and each year. Admins can choose whose, and
  everyone finds it in Jellyfin's own menu.

It was built for [JellyMold](https://jellymold.app), an iPhone and iPad player for Jellyfin, and its API is open to
any app.

## Install

Works with **Jellyfin 10.10.7** and **Jellyfin 12.1 or later**. The right build installs itself.

1. In Jellyfin, open **Dashboard → Plugins**, go to **Repositories**, and add:
   - Name: `JellyMold Companion`
   - URL: `https://raw.githubusercontent.com/darkejon/jellymold-companion/main/manifest.json`
2. Open the **Catalog**, find **JellyMold Companion** under *General*, and install it.
3. **Restart Jellyfin.** On Jellyfin 10.10 with Playback Reporting installed, restart it where it runs (Docker, a NAS
   package, its service) rather than with the dashboard's Restart button, which stops such a server instead.

Updates install themselves, and the plugin restarts Jellyfin to finish them, at 04:00 when nothing is playing (a
setting). With Playback Reporting installed it does not, and the settings page says when a new version is waiting.

Downloads of the plugin are counted on their way to GitHub, by a small Cloudflare Worker that keeps the release, the
build and the Jellyfin version of each one, and nothing about who downloaded it
([services/downloads](services/downloads/src/index.js)). The plugin itself sends nothing for this.

Recording starts straight away for everyone. Settings are under **Dashboard → Plugins → JellyMold Companion**:
what to record, who to record, the shortest play that counts, how many backups to keep, and export.

### Where the history is kept

`<Jellyfin data folder>/data/jellymold/history.db`, with nightly copies in `backups/` beside it (a Jellyfin
scheduled task, *Back up watch history*, at 03:00). A backup of your Jellyfin data folder includes it. Uninstalling
the plugin leaves it in place, so reinstalling carries on where it left off.

## For app developers

The API is under `/JellyMold/v1` and uses a person's ordinary Jellyfin sign-in. See [docs/api.md](docs/api.md).
`GET /JellyMold/v1/Info` answers 401 without a sign-in when the plugin is installed and 404 when it is not.

## For contributors

- [docs/design.md](docs/design.md) — the design, and every decision taken (§19)
- [CLAUDE.md](CLAUDE.md) — how the project is run: the test servers, the rules, the tools
- `tools/` — `load-local.sh` (install into a local Jellyfin.app), `docker-10.10.sh` and `setup-test-server.py` (a
  Jellyfin 10.10.7 test server), `docker-plex.sh` (a Plex server, for the Plex import), `live-check.py` (an end-to-end check against a real server), `package.sh` and
  `check-release.sh` (release), `downloads.py` (how many times each release was downloaded)
- `services/downloads` — the Worker that counts downloads

```bash
~/.dotnet/dotnet test tests/JellyMoldCompanion.Core.Tests
```

## Licence

GPL-3.0, like the Jellyfin libraries it is built against. The API description in [docs/api.md](docs/api.md) is
also released under CC0, so an app can be written from it under any licence.
