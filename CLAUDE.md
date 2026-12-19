# JellyMold Companion

A Jellyfin server plugin: a permanent, per-person record of everything watched and listened to on the
server, plus services that make the JellyMold iPhone/iPad app faster and richer. GPL-3.0, to be published as
a public repository, `darkejon/jellymold-companion`.

**Read before planning any work:**

- `docs/brief.md` — the brief, written in the app's own sessions (copied from the app repository)
- `docs/design.md` — the design. §19 holds the decisions taken and anything still open; §14 what differs on
  Jellyfin 12.
- `docs/api.md` — the API contract the app integration is built from (CC0)
- `docs/manual-tests.md` — what needs a person; add to it when something lands that the checks cannot judge

The maintainer is a UX designer, not a developer: they read code, run builds and make product and design
calls. Decisions with real trade-offs are presented, not quietly made. Write plainly. Small commits, one per
logical step; commit only when asked.

---

## Hard rules

1. **Never install on, or test against, JRDisk without asking.** It is the maintainer's real server
   (Synology, `192.168.4.126:8096`, Jellyfin 12, so it takes the 12 build; it ran 10.10.7 until it moved, by
   2026-11-30) and holds their real library and watch data.
2. **Never `sudo`.** The .NET 10 SDK lives in `~/.dotnet` (builds both targets). Put it on the path:
   `export PATH="$HOME/.dotnet:$PATH"`.
3. **The JellyMold app repository (`../JellyMold`) is read-only from here.** Integrating the plugin into the
   app is done in the app's own sessions.
4. **Never print a secret.** Sign in through `op run --env-file=.env.op -- …` and keep tokens out of command
   output. `.env.op` holds 1Password references only, and is gitignored.
5. **Pin Jellyfin packages exactly**, and never ship them: the zip holds the plugin's two assemblies and
   `meta.json`, nothing else. A second copy of a Jellyfin or SQLite library in the plugin folder is a known way
   to break a server.
6. **History is never deleted by the plugin.** Migrations only add (design §10.2); a test fails the build on
   anything destructive. Add a migration as `Storage/Migrations/000N_name.sql` and bump `SchemaVersion`. The one
   exception: a deleted account's history, when the server's admin has turned on its removal (design decision 35).
7. **No Jellyfin types outside `src/Jellyfin.Plugin.JellyMoldCompanion/Jellyfin/`.** The core library is shared by
   both builds and tested without a server.

---

## Layout

| | |
|---|---|
| `src/JellyMoldCompanion.Core` | Counting rules, recorder, database, queries. No Jellyfin types. `net8.0;net10.0`. |
| `src/Jellyfin.Plugin.JellyMoldCompanion` | What Jellyfin loads: the adapter and listeners (`Jellyfin/`), the API (`Api/`), the backup task, the settings page. |
| `tests/JellyMoldCompanion.Core.Tests` | xUnit, on a real SQLite file. Scenario tests read like the playback they describe (`Harness`). |
| `tools/` | Loading, test servers, live check, packaging — below. |
| `services/downloads` | The Cloudflare Worker the manifest's zip addresses point at: counts each download, sends it on to GitHub (design §13a). Plain JavaScript, no dependencies. |

## The two builds

| | Jellyfin | Target | Plugin version | Tested on |
|---|---|---|---|---|
| **10.10** | 10.10.7 | `net8.0`, `JELLYFIN_10_10` | `10.<release>` | Docker, `localhost:8097` |
| **12** | 12.1+ | `net10.0`, `JELLYFIN_12` | `12.<release>` | The local server, `localhost:8096` |

The release (`0.1.0`) is `ReleaseVersion` in `Directory.Build.props`. A plugin version starts with the Jellyfin
major so a 12 server never installs the 10.10 build (design §13a).

## Building and checking

```bash
dotnet test tests/JellyMoldCompanion.Core.Tests        # the rules, ~1 s
dotnet build -c Release                                # both builds
tools/load-local.sh                                    # install the 12 build into the local server
tools/docker-10.10.sh load                             # install the 10.10 build into the Docker server
tools/docker-plex.sh up                                # a Plex Media Server for the Plex import (§8.7), 127.0.0.1:32400
JELLYFIN_TOKEN=… tools/live-check.py                   # play a film and an episode, check what was recorded (~2 min)
JELLYFIN_TOKEN=… [JELLYFIN_VIEWER_TOKEN=…] tools/review-check.py --server …   # rate, re-rate, delete, export (reviews)
JELLYFIN_TOKEN=… [JELLYFIN_VIEWER_TOKEN=…] tools/elsewhere-check.py --server …   # ratings and history from other servers (§7a)
JELLYFIN_TOKEN=… tools/segment-check.py --server … [--write]   # learned skip segments, and refusing bad ones (--write: Docker only)
tools/package.sh "What changed"                        # both zips + manifest.json
JELLYFIN_TOKEN=… tools/catalog-install.py --server …   # install from the published repository, as an admin would
(cd services/downloads && node --test)                 # the downloads Worker
tools/check-release.sh                                 # each zip of the release, through the published manifest, MD5 checked
op run --env-file=.env.op -- tools/downloads.py        # downloads of each release: GitHub's, and the Worker's by Jellyfin version
```

**Releasing:** `package.sh`, commit the manifest, push, then `gh release create v<release>` with both zips — the
manifest already points at that tag. Then `tools/check-release.sh` before telling anyone. `package.sh` refuses while the
downloads Worker does not answer: every install and update goes through it.

**The downloads Worker** deploys with `cd services/downloads && wrangler deploy`, to the maintainer's Cloudflare
account; ask first. It keeps no logs and writes only what `src/index.js` lists. Never add a log, an address, a country
or an id to it. Its counts need `CLOUDFLARE_ANALYTICS_TOKEN` (Account Analytics: Read, the VirtueApps account) in
`.env.op`; `downloads.py` takes the account from Wrangler's sign-in.

**Jellyfin restarts in-process and does not reload a build copied over the old one.** A new build needs the server
process restarted: `load-local.sh` quits and reopens Jellyfin.app, and `docker-10.10.sh load` restarts the container.
`POST /System/Restart` alone leaves the old code running. (A catalog update, in a folder of its own, *is* loaded by
it: design §13a.)

### The local test server (Jellyfin 12.1)

- `http://localhost:8096`, server name *Mac-mini*. The native **Jellyfin.app**, not Docker.
- Data: `~/Library/Application Support/jellyfin` — plugins in `plugins/`, logs in `log/`, the history in
  `data/jellymold/history.db`.
- Accounts: `claude` (admin — `MAC_MINI_JELLYFIN_USER` / `MAC_MINI_JELLYFIN_PASSWORD` in `.env.op`) and `jon`
  (admin). No ordinary account.
- Libraries: *Movies*, *TV Shows*, *Minecraft videos* — the maintainer's own files. Never delete from them.

### The Docker test server (Jellyfin 10.10.7)

- `tools/docker-10.10.sh up`, then `tools/setup-test-server.py setup` once. `http://localhost:8097`, bound to
  localhost only, config in `.docker/` (gitignored).
- Accounts `admin` and `viewer` (ordinary), passwords generated into `.docker/jellyfin-10.10/test-users.json`.
  `tools/setup-test-server.py token viewer` prints a token for scripts to capture. **Signing in again as the same
  device replaces that device's token**, so a script running alongside another signs in as its own device:
  `token viewer idle`.
- **Pass tokens to scripts in an environment variable, never as an argument** — a process listing shows arguments
  (it happened once, 2026-10-30; the token was signed out).
- Library: `test-media/` (gitignored), generated by `tools/make-test-media.sh` — films, a series, an album, a book
  in one file and a book in chapter files. Jellyfin's metadata providers match some of them to real titles; harmless.
- **Playback Reporting 16** is installed on it (the official plugin, from the catalog), so its database is real:
  `.docker/jellyfin-10.10/config/data/playback_reporting.db`. With it installed, **Jellyfin's own restart
  (`POST /System/Restart`, the dashboard's button) stops this server for good** (design §13a): restart it with
  `docker restart jmc-jellyfin-10.10`, or `docker start` it if it has stopped. Two of its rows were dated back to September by hand
  (`sqlite3`), so an import has something from before the cutover; one is a deleted episode that never existed.
- OrbStack runs Docker here: `open -a OrbStack` if `docker` cannot connect.

### The Docker Plex server (for the Plex import)

- `tools/docker-plex.sh up`: `http://localhost:32400`, config in `.docker/plex/` (gitignored), `test-media/` read-only.
  Linked to a free Plex account the maintainer made for testing (2026-12-19); signing in on Plex's page is theirs to do.
- Requests from this Mac and from other containers need no Plex token (`ALLOWED_NETWORKS`), so scripts can set it up.
- **A play needs Plex's playback reports** (`/:/timeline`, playing then stopped at the end): marking a title watched
  (`/:/scrobble`) does not put it in Plex's history. Other accounts and older plays were written into its database with
  `Plex SQLite`, with the server stopped.
