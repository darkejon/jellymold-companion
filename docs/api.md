# JellyMold Companion — API, version 1

*This document is released under [CC0](https://creativecommons.org/publicdomain/zero/1.0/): write a client from it
under any licence (design §13). The plugin itself is GPL-3.0.*

Base path **`/JellyMold/v1`** on the Jellyfin server. JSON in Jellyfin's own style: PascalCase names, ids as
32-character hex GUIDs, dates in UTC (ISO 8601), durations in **seconds**. Null fields may be left out.

## Signing in, and whose data

Every endpoint takes a person's ordinary Jellyfin sign-in — the same `Authorization: MediaBrowser … Token="…"`
header as the rest of Jellyfin's API. No admin rights are needed for your own data.

- **The data is the signed-in person's.** It is read from their sign-in, never from the path or body.
- **`UserId`** (a query parameter on most endpoints) is honoured only for admins. Anyone else naming another person
  gets **403**.
- **An API key** signs in as an admin with no person, so it must always pass `UserId` (**400** otherwise).
- **No GET changes anything.** Pages are at most 500 items.

| Response | Meaning |
|---|---|
| 401 | Not signed in — and, on `GET /Info`, the plugin *is* installed |
| 404 on `GET /Info` | The plugin is not installed |
| 403 | Signed in, but not allowed (someone else's data, or an admin endpoint) |
| 400 | A bad input; `Detail` says which |

## The objects

### `ItemRef` — what an item was

Kept with every record, so it outlives the item being deleted. Carries what an app needs to merge the same media
across servers.

| Field | |
|---|---|
| `Id` | Jellyfin item id |
| `Type` | `Movie`, `Episode`, `Video`, `Audio` (a song), `AudioBook`; in a review only, also `Series` and `Season` |
| `Name`, `OriginalTitle`, `ProductionYear`, `RuntimeSeconds` | |
| `SeriesId`, `SeriesName`, `SeasonId`, `SeasonNumber`, `EpisodeNumber`, `EpisodeNumberEnd` | Episodes; a season has `SeriesId`, `SeriesName` and `SeasonNumber` (0 is Specials) |
| `AlbumId`, `AlbumName`, `Artists`, `AlbumArtists` | Music and audiobooks |
| `ProviderIds`, `SeriesProviderIds` | As Jellyfin holds them: `{"Tmdb": "603", "Imdb": "tt0133093"}` |
| `InLibrary`, `RemovedAt` | Whether it is still in the library; when it left |
| `Origin` | `Library`; `Import` for media only an import mentioned, perhaps never on this server; `OtherServer` (from release 0.11.0) for a title known only from another server, through the person's app ([below](#a-persons-record-from-other-servers-design-7a)) |

### `HistoryEntry` — a viewing, or a listen

One or more sessions of an item, until it is finished or given up on. Watching something again is a new entry.

| Field | |
|---|---|
| `Id` | |
| `Item` | `ItemRef` |
| `Kind` | `Played`, `Marked` (ticked watched without playing), `Imported` |
| `Source` | `live`, `client` (posted by an app after watching offline), an import's name, or `other-server` (from release 0.11.0: watched on another server, sent by the person's app) |
| `Status` | `InProgress`, `Completed`, `Abandoned` (left unfinished for 60 days, or started again from the top) |
| `StartedAt`, `LastActivityAt`, `CompletedAt` | |
| `CompletedBy` | `Position` (played to the completion point), `Mark` (ticked), `Import` |
| `FurthestSeconds` | The furthest point reached |
| `ActualSeconds` | Media time that advanced while playing. Pauses, seeks and buffering excluded. |
| `WallSeconds` | Real time spent playing — differs from actual at other speeds |
| `CreditedSeconds` | **The full running time if completed by playing; otherwise the actual time.** A tick credits nothing. |
| `Estimated` | True for imported history with no real durations |
| `Ordinal` | 1 the first time this person watched it, 2 the second… |
| `Sessions` | How many sessions it took |
| `Server` | For `Source: other-server` only: `{ "Id", "Name", "EntryId" }`, the server it was watched on and the entry's id there |
| `Undated` | `true` for a tick from another server with no date: its dates read `0001-01-01T00:00:00Z`, and it falls in no year or day. Left out otherwise |

**When something counts as completed** (`GET /Info` reports the numbers in force): films, episodes and other videos
at the server's resume percentage (90 by default); audiobooks with fewer than the server's audiobook minutes left (5);
songs once half, or four minutes, has actually been heard.

### `SessionEntry` — one continuous play

`Id`, `ItemId`, `EntryId` (its `HistoryEntry`, or null for a short play that counted for nothing), `Source`, `Client`,
`DeviceName`, `PlayMethod`, `StartedAt`, `EndedAt`, `StartPositionSeconds`, `EndPositionSeconds`, `FurthestSeconds`,
`ActualSeconds`, `WallSeconds`, `PausedSeconds`, `Seeks`, `Counted`, and `EndReason`: `stopped`, `replaced` (another
item started on the same device), `idle` (the app vanished and Jellyfin's idle timer ended it), `session-ended`,
`restart` (the server went down mid-play), `swept`, `looped` (repeat one), `client`.

### `Page<T>`

`{ "Items": [ … ], "TotalRecordCount": 1234, "StartIndex": 0 }`

## Endpoints

### `GET /Info`

Whether the plugin is here, and the rules it counts by.

```json
{
  "Name": "JellyMold Companion", "PluginVersion": "12.0.1.0", "ApiVersion": 1,
  "Features": ["history", "summary", "changes", "clientSessions", "export", "sessions", "reviews"],   // and "ratings" with a working MDBList key
  "Server": { "Version": "12.1.0", "TimeZone": "Europe/London", "UtcOffsetSeconds": 0 },
  "Recording": true,
  "Update": { "Waiting": "12.0.8.0", "RestartAt": "2026-11-20T09:00:00Z" },
  "Rules": { "CompletionPercent": 90, "AudioBookCompletionMinutesLeft": 5, "MusicListenedFraction": 0.5,
             "MusicListenedSeconds": 240, "MinimumVideoSeconds": 60, "MinimumMusicSeconds": 30,
             "MinimumAudioBookSeconds": 60, "RecordedKinds": ["Audio", "AudioBook", "Episode", "Movie", "Video"] },
  "Reviews": { "TextCharacters": 100000 },
  "You": { "UserId": "…", "IsAdmin": false, "Recorded": true, "RecordingSince": "2026-10-30T17:07:48Z",
           "Trakt": { "Installed": true, "Linked": true } }
}
```

**`remoteAccess`** (from release 0.18.0) is in `Features` where `GET /RemoteAccess` answers
([below](#get-remoteaccess)): how this server is reached from outside its LAN, for an app's remote access settings. Both
builds have it. Without it, an app has only what it can see from outside.

**`titleSearch`** (from release 0.14.0 — *provisional: the number is the next release's, not yet set*) is in
`Features` where the plugin can find films and shows outside the library through the server's own TMDb provider
([Titles outside the library](#titles-outside-the-library-decided-2026-12-08)): `GET /Titles/Search` and
`GET /Titles/Series/{tmdbId}/Seasons`. Both builds have it. It is left out only where Jellyfin's TMDb provider cannot be
found, which an ordinary server never is; the server log says why. Without it, an app finds titles elsewhere (Seerr) or
not at all.

**`statsPeriods`** (from release 0.16.0) is in
`Features` where `/Summary`, `/Films` and `/Series` take a period (`From`, `To`) and `GET /Days` gives the history a day
at a time ([below](#get-summarytzeuropelondonrecent5fromto)). Without it, a period is ignored and everything is all time.

**`seasonReviews`** (from release 0.13.0) is in `Features` where a season can be rated as well as a film, an episode
or a series ([Reviews](#reviews-design-16-idea-17)), by its id or by title. Without it, a season is refused.

**`reviewsByTitle`** and **`otherServerHistory`** (from release 0.11.0) are in `Features` where the plugin keeps a
person's ratings of titles from anywhere and their history from other servers
([below](#a-persons-record-from-other-servers-design-7a)). Without them, an app keeps doing what it did: ratings of this
server's own items only, and no history from elsewhere.

**`reviews`** (from release 0.10.0) is in `Features` where the plugin keeps each person's ratings and short reviews
([Reviews](#reviews-design-16-idea-17), below). A plugin that answers `/Info` without it is installed but too old for
them. **`Reviews.TextCharacters`** (from release 0.10.1) is how many characters of words a review may have,
counted as a person counts them. From release 0.15.0 it is 100,000, so a review brought in from Letterboxd is kept
whole, and an app sending a review it holds sends all of it; JellyMold still lets a person type 700, and shows no more
than that of a longer one. 700 from 0.10.1 to 0.14.0. Absent on 0.10.0, which takes 280 and refuses a rating whose
words are longer, so an app fits its words to the number, or to 280 where it is absent.

**`You.Trakt`** (from release 0.10.0; absent before it) says whether Jellyfin's Trakt plugin is running on the server,
and whether the caller has linked their Trakt account to it, which the Trakt plugin's own calls tell only admins. It is
for sending a rating to Trakt through that plugin, `POST /Trakt/Users/{userId}/Items/{itemId}/Rate?rating=1…10`, which
answers 200 having done nothing for someone not linked.

- `Installed` — the Trakt plugin is loaded and running, so its calls answer. Disabled is false.
- `Linked` — the caller has linked their Trakt account to it: the Trakt plugin's own test before it sends a rating (an
  entry for the person with an access token). False when the Trakt plugin is not installed. **Null when it cannot be
  told**: signed in with an API key, which has no person, or a version of the Trakt plugin whose settings this plugin
  does not know how to read (it reads versions 26, for Jellyfin 10.10, to 33, for 12.1). Nothing about the Trakt account
  itself is given.

**`Server.TimeZone`** (from release 0.9.0; absent before it) is the zone the server's clock runs in, as an IANA name,
and `UtcOffsetSeconds` its offset from UTC now, summer time included. Jellyfin keeps an account's allowed hours
(Parental control › Access schedule) in that zone and never says which it is, so an app can warn before the hours end
and say when they open again only by asking here (design §16 idea 15). `TimeZone` is null for a zone with no IANA name;
the offset is always there.

**`episodeNotifications`** (from release 0.9.0) is in `Features` while the plugin tells JellyMold apps about new
episodes (design §16 idea 16): for each show somebody here requested through Seerr and asked to hear about each episode
of, it sends JellyMold's notification relay the show's name and ids, and each new episode's season, number, title and
id, batched per series. Absent where the plugin is older or the admin has switched it off. The plugin's side of the relay
is in the app repository, `docs/seerr-notifications.md`.

From release 0.12.0 each notice also says how long each of its seasons is, so the relay can tell a whole season from
part of one (design §19, decision 26). Beside `episodes` the body has `seasons`:

```json
"seasons": [ { "season": 1, "episodes": 10 }, { "season": 2, "episodes": 9 } ]
```

- `episodes` is the season's **total**, as TMDB lists it, not the number in this notice. Whole numbers, 1 to 1000.
- One entry for each season in the notice whose length is known; never season 0 (specials). A season whose length is
  unknown is left out, and with none known there is no `seasons` at all, as from an older plugin.
- A season is whole when the notice holds every episode number from 1 to its length.
- **A double episode** (one file holding `S01E01-E02`) is an entry in `episodes` for each number it holds, with the
  same `name` and `jellyfinId` in each, so a season of nine files and ten episodes can be whole. This is so with or
  without `seasons`.

**`Update`** (from release 0.8.0; absent before it) is a newer version of the plugin, installed by Jellyfin and
waiting for Jellyfin to restart (design §13a). Until then the server goes on running `PluginVersion`, and `Features`
describes that version. Each field is left out when it has no value, so `"Update": {}` means nothing is waiting:

- `Waiting` — the version waiting.
- `RestartAt` — when the plugin will restart Jellyfin for it: the start of the quiet hours set on the settings page
  (04:00 on the server's clock by default), as an instant in UTC. It restarts only while nobody is playing and no
  scheduled task is running, any time in the three hours from then, or else the next night. A time in the past means
  it is in those hours now, waiting for playback to end.
- `NoRestart` — instead of `RestartAt`, why the plugin will not restart Jellyfin for it: `off` (switched off on the
  settings page), `playbackReporting` (Playback Reporting is installed, and with it Jellyfin's own restart stops a
  10.10 server instead of restarting it), or `tried` (it restarted Jellyfin once for this version, which is still
  waiting). The server's owner has to restart Jellyfin where it runs.

An app can tell an admin about a version waiting, as the settings page does. Restarting from the app is Jellyfin's
own `POST /System/Restart`, which has the same trouble with Playback Reporting.

### `GET /Summary?Tz=Europe/London&Recent=5&From=…&To=…`

The stats page in one request. `Tz` is an IANA time zone (UTC if absent or unknown); a day runs 04:00 to 04:00 in it,
so a 1 a.m. episode belongs to the evening it started. `Recent` (1–50) is how many films and series each list holds.

**A period** (from release 0.16.0, `statsPeriods`): `From` and `To` (UTC times, `From` in and `To` out; either may be
left off) count only the viewings in it, as JellyMold's *This month* and *This year* do. Each viewing falls in it by
**one date, when it finished, or else when it was last watched**, and is never split at the edge: a film started on
30 November and finished after midnight is December's, all of it. Then everything is counted as for all time — films,
episodes, the time, the lists, the streaks, the years, music and books — with one exception: **a series' progress is its
whole progress**, so its `EpisodesWatched`, `EpisodesInLibrary` and `Finished` say how far through it the person is, and
`Series.Finished` counts the series watched in the period that are finished. A period takes nothing it cannot date: a tick
from another server with no date is in all time only. **400** where `To` is not after `From`. The stats page on the web
sends the calendar's month or year so far, from midnight in the viewer's own time zone.

```json
{
  "GeneratedAt": "…", "AsOf": "<change token>",
  "Films":    { "Watched": 212, "Viewings": 240, "UnderWay": 3, "ActualSeconds": 0, "CreditedSeconds": 0,
                "AverageRuntimeSeconds": 7020, "Longest": FilmRow, "Recent": [FilmRow] },
  "Episodes": { "Watched": 3412, "Viewings": 3500, "ActualSeconds": 0, "CreditedSeconds": 0, "AverageRuntimeSeconds": 2580 },
  "Series":   { "Started": 88, "Finished": 21, "MostWatched": SeriesRow, "Recent": [SeriesRow] },
  "Total":    { "ActualSeconds": 0, "CreditedSeconds": 0, "WallSeconds": 0 },
  "Streaks":  { "CurrentDays": 4, "LongestDays": 37, "LongestFrom": "2026-03-02", "LongestTo": "2026-04-07" },
  "TopFilms": [FilmRow], "TopSeries": [SeriesRow], "Recent": [HistoryEntry],
  "ByYear":   [{ "Year": 2026, "Viewings": 812, "ActualSeconds": 0, "CreditedSeconds": 0 }],
  "Music":      { "Listens": 9120, "ActualSeconds": 0, "CreditedSeconds": 0, "TopArtists": [{ "Name": "…", "Listens": 0 }],
                  "TopAlbums": [{ "Name": "…", "Listens": 0 }], "TopTracks": [{ "Item": ItemRef, "Listens": 0 }] },
  "AudioBooks": { "Finished": 14, "UnderWay": 2, "ActualSeconds": 0 }
}
```

`Watched` counts each film or episode once however often; `Viewings` counts every completed viewing. Films, episodes,
series, totals, streaks and years cover video only; music and audiobooks have their own blocks.

**`FilmRow`**: `Item`, `Finished`, `Viewings`, `LastWatched`, `RuntimeSeconds`, `PositionSeconds` (how far into a film
under way; null when finished), `ActualSeconds`, `CreditedSeconds`.

**`SeriesRow`**: `SeriesId`, `Name`, `ProviderIds`, `EpisodesWatched`, `EpisodesInLibrary` (null once the series has
left the library), `Finished`, `InLibrary`, `LastWatched`, `ActualSeconds`, `CreditedSeconds`.

### `GET /Films?Order=recent|title&StartIndex=0&Limit=100` · `GET /Series?Order=recent|mostWatched|mostComplete|title&…`

Every film, or every series, watched or under way: the stats page's *More* lists. `Page<FilmRow>` / `Page<SeriesRow>`.
`From` and `To` (from release 0.16.0) narrow them to a period as `/Summary`'s do: the series with an episode watched in
it, their time the period's and their progress the whole.

### `GET /Days?Tz=Europe/London&From=2026-12-01&To=2027-01-01`

The watch history a day at a time (from release 0.16.0, `statsPeriods`), for a calendar or a chart: every day with a film
or an episode on it, oldest first, and on each what was watched that day, **each title once however often**, the latest
first. A day runs 04:00 to 04:00 in `Tz`, as the streaks' do; a viewing is on the day it finished, or else was last
watched, so a film watched twice is on both days and one watched over two evenings is on the second. Copies of one title
are one title. A tick with no date is on no day. `From` and `To` are days, the first in and the second out; without them,
every day. **400** for a `From` or `To` that is not a day, or a `To` not after `From`.

```json
{ "Days": [ { "Day": "2026-12-05", "Entries": [ { "Item": ItemRef, "At": "2026-12-06T00:58:00Z", "FinishedThatDay": true } ] } ] }
```

**`FinishedThatDay`** (from release 0.17.0): a viewing of it reached
the end on that day, which is what the stats count. A film finished last year and started again today is not finished
today. For a summary that counts only finished films and episodes, as JellyMold's *Include unfinished* switch does when
off.

### `GET /History?From=…&To=…&Kind=Movie,Episode&StartIndex=0&Limit=100`

The history, most recent activity first. `Page<HistoryEntry>`. `Kind` takes any of `Movie`, `Episode`, `Video`,
`Audio`, `AudioBook`, comma-separated.

### `GET /Items/{itemId}/History`

One item's entries (including any under an earlier copy of the same media) and its sessions. Works for items gone
from the library. `{ "Entries": [HistoryEntry], "Sessions": [SessionEntry] }`.

### `GET /Changes?Since=<token>&Limit=500`

Everything changed since a token, for keeping a cached copy up to date by deltas.

```json
{ "Changed": [HistoryEntry], "Removed": ["<entry id>"], "Next": "<token>", "More": false, "Resync": false }
```

- First call: no `Since` — returns everything, in pages.
- **`More: true`** — call again straight away with `Next`.
- **`Removed`** — entries that no longer count (a tick taken back within a day, an import undone, a record superseded
  by a better source's account of the same viewing, an entry from another server taken back). Drop them.
- **Entries from other servers** (from release 0.11.0) come with `Source: "other-server"` and `Server`. They are the
  person's own record of what they watched elsewhere, sent here by their app; an app that also reads that other server
  should count each once, by `Server.Id` and `Server.EntryId`.
- **`Resync: true`** — the token was from another database (it was restored from a backup): this answer starts from
  the beginning, and the cached copy should be replaced rather than updated.

### `GET /Sessions?ItemId=…&From=…&To=…` · `GET /Sessions/{sessionId}`

The diagnostics. The second returns the session with its raw events — start, pause, resume, seek, stop, idle-stop,
played-flag-on/off, resumable-on/off (when Jellyfin's own watched tick or resume point changed, and why), and more:
`{ "Session": SessionEntry, "Events": [{ "At", "Kind", "ItemId", "SessionId", "PositionSeconds", "Detail" }] }`.

### `POST /ClientSessions`

Watching an app did with no server contact (a download on a plane). Post it **before** replaying the stop and the
watched tick to Jellyfin, so the tick is recognised as confirming it.

```json
{ "Sessions": [ {
    "ClientSessionId": "3F2C…", "ItemId": "…",
    "StartedAt": "2026-10-28T19:02:11Z", "EndedAt": "2026-10-28T19:47:40Z",
    "StartPositionSeconds": 0, "EndPositionSeconds": 2600, "FurthestPositionSeconds": 2600,
    "ActualSeconds": 2600, "WallSeconds": 2600, "PausedSeconds": 120, "PlaybackRate": 1.0,
    "DeviceName": "iPhone", "Client": "JellyMold" } ] }
```

Answer: `{ "Results": [{ "ClientSessionId", "Result": "Accepted" | "Duplicate" | "Rejected", "Reason", "SessionId" }] }`.

- At most 200 a request. `ClientSessionId` is yours, up to 100 characters; posting the same one twice is a
  `Duplicate`, as is a session the server also heard live (`overlapsLiveSession`).
- `Rejected` reasons: `unknownItem`, `notRecorded`, `inTheFuture`, `olderThanAYear`, `badTimes` (ended before it
  started, or longer than a day), `implausibleSeconds`, `positionOutOfRange`, `badClientSessionId`, `notRecording`.

### `GET /Export?Format=json|csv`

The signed-in person's whole history, and their reviews, as a file. Admins may pass `UserId`, or `All=true` for
everyone (with anyone who has reviews here but is not recorded).

- **JSON**: each person has `Reviews` (from release 0.10.0) beside `History` and `Sessions`.
- **CSV**: one row a viewing, then, after each person's viewings, one row a review (from release 0.10.0): `kind` is
  `Review`, the item's columns are filled in, and the columns `rated_at`, `stars` (out of five, so `3.5`) and `review`,
  the words, follow `in_library`. A viewing's row leaves those three empty.
- **Entries from other servers** (from release 0.11.0) are in both: JSON entries carry `Server`, and the CSV's last
  column, `server`, names the server (empty for this server's own). A tick with no date has empty dates in the CSV.
- Reviews the person deleted are not exported.

### Imports — past history (design §8)

Everything watched before the plugin was installed comes from imports. **Jellyfin's own watch state** is imported for
each person automatically, once, as their baseline. The rest are run by hand:

1. **`POST /Imports/{source}/Preview`** reads the source and answers what importing it would do. Nothing is written.
2. **`POST /Imports/{importId}/Commit`** applies exactly that.
3. **`POST /Imports/{importId}/Undo`** takes it back: its entries stop counting (they are kept, as `Undone`), and
   anything it had replaced counts again. Anything played since that carried one of its entries on is kept as an
   entry of its own (`Source: live`), with only the time played: in the change feed, one entry removed and one new.
   Ratings it brought in are deleted, as the person's own deletion would be (a marker, so their devices hear of it),
   unless the person has rated or deleted them since; a rating the import replaced is not put back. It answers
   `{ "Undone": 380, "ReviewsUndone": 212 }`. An import undone can be previewed and committed again, ratings too.

| `source` | Who | Needs a file |
|---|---|---|
| `jellyfin` | Anyone, for themselves (it already ran) | no |
| `playback-reporting` | Admin only — it holds everyone's plays | no |
| `trakt-export` | Anyone, for themselves | Trakt's history JSON, or its watched-movies / watched-shows JSON |
| `letterboxd` | Anyone, for themselves | Letterboxd's export zip, or one of its `diary.csv`, `watched.csv`, `ratings.csv`, `reviews.csv` |
| `csv` | Anyone, for themselves | The CSV below |
| `plex` | Admin only — everyone's plays on a Plex server they own (from release 0.21.0) | no: the body says which server, and whose account is whose |

Admins may pass `UserId` to import for someone else. **The file is the request body** (`Content-Type: text/csv`,
`application/json` or `application/zip`), or a file in a multipart form; at most 20 MB.

**Letterboxd** (from release 0.15.0; `diary.csv` or `watched.csv` before it) brings in history and the person's
ratings and reviews, from the zip letterboxd.com › Settings › Data › Export gives, or from one of its files:

- **History** from `diary.csv`, each entry on its watched date, and from `watched.csv` for films the diary never
  logged. `ratings.csv` and `reviews.csv` add no history: their dates are when a film was rated or reviewed.
- **One rating a film**, written as the person's own review of it: its current stars from `ratings.csv` (half stars × 2),
  with the words of its newest review in `reviews.csv`, rated at the later of the two dates. From `diary.csv` alone,
  the stars of each film's latest entry. **The latest rating wins**, as with any review: one the person has made here
  since stays. Words are kept whole, however long, as plain text in one paragraph (Letterboxd's formatting tags go).
- **A review with no stars** is left out, as a rating needs half a star at least, and counted: preview again with
  **`unstarredAsHalfStar=true`** to bring them in at half a star.
- **Films are matched by title and year.** Those the library does not have under that title are looked up on TMDB
  through the server's own TMDb provider, as `/Titles/Search` does: one found is matched to the library by its TMDb id
  (a different title here), or kept with TMDB's ids, so a rating of it meets the library's copy once there is one. A
  large export takes a while: TMDB is asked about four films at a time, for up to four minutes.

The preview and the commit answer with a report:

```json
{ "ImportId": "…", "Source": "letterboxd", "UserId": "…", "Rows": 412,
  "New": 380, "AlreadyImported": 0, "Duplicates": 22, "Replaces": 6, "AfterCutover": 4, "Unmatched": 31,
  "Sample": [{ "Title": "Paris, Texas (1984)", "When": "2024-03-08T12:00:00Z", "Outcome": "New, not in this library" }],
  "UnmatchedTitles": ["…"], "Notes": ["Letterboxd gives no provider ids, so films are matched by title and year."],
  "ReviewRows": 240, "Reviews": 212, "ReviewsAlreadyHere": 0, "ReviewsNewerHere": 3, "ReviewsWithoutStars": 25,
  "ReviewsAtHalfStar": 0, "ReviewsNotInLibrary": 61,
  "ReviewSample": [{ "Title": "Stalker (1979)", "Rating": 9, "Words": "…", "RatedAt": "2023-01-15T12:00:00Z", "Outcome": "New, not in this library" }] }
```

- **`AlreadyImported`** — importing twice adds nothing.
- **`AfterCutover`** — dated after recording began for that person; live recording has it. Never for Plex, whose plays
  are another server's: they are kept whenever they were.
- **`Duplicates`** — the same viewing (within 12 hours; 24 against Jellyfin's estimated dates) is already recorded from
  a better source, and this one is kept but not counted. **`Replaces`** — this import is the better source. The order
  is live › offline sessions › Playback Reporting › Trakt, Plex › files › Jellyfin's watch state.
- **`Unmatched`** — not in this library; kept with the title and ids the source gave (`Origin: "Import"`).
- **`Review…`** (Letterboxd, from release 0.15.0): **`ReviewRows`** films with a rating or review in the file;
  **`Reviews`** written (a preview's to write); **`ReviewsAlreadyHere`** just as the file has them;
  **`ReviewsNewerHere`** where a newer rating, or the person's deletion, is here and stays; **`ReviewsWithoutStars`**
  left out for having no stars, or **`ReviewsAtHalfStar`** brought in at half a star; **`ReviewsNotInLibrary`** of
  those written, films not in this library.

Imported entries are `Kind: "Imported"`. Those from sources without durations (Jellyfin's watch state, Trakt, files)
are `Estimated: true` and credited the running time where it is known. Playback Reporting brings real seconds, and its
plays become sessions, so they count towards streaks.

**Plex** (from release 0.21.0, design §8.7) brings over a household's history from a Plex Media Server, for an admin
who owns it. Signing in is Plex's own, on Plex's page; the plugin keeps the Plex token in memory only, never returns it,
and forgets it an hour after it was last used. Admins only, in this order:

1. **`POST /Imports/Plex/SignIn`** — `{ "PinId": 4242, "Page": "https://app.plex.tv/auth#?…", "ExpiresAt": "…" }`.
   Open `Page` in a new tab: the admin signs in there and allows *JellyMold Companion*.
2. **`POST /Imports/Plex/SignIn/{pinId}/Check`** every few seconds — `{ "SignedIn": false, "Expired": false }` until
   the code is used (`SignedIn: true`) or runs out (`Expired: true`).
3. **`GET /Imports/Plex`** — `{ "SignedIn": true, "Servers": [{ "Id": "…", "Name": "Home" }], "SharedServers": 1 }`: the
   Plex servers the account owns. A server shared with the account cannot be imported from: only its owner's sign-in
   reads everyone's plays.
4. **`GET /Imports/Plex/Servers/{serverId}/Accounts`** — reads the server's whole history the first time (a minute on a
   big one), and answers its Plex accounts that have plays of films or episodes, each paired with the person here of
   the same name, or `null`:
   `{ "Server": "Home", "Plays": 8211, "Accounts": [{ "AccountId": 1, "Name": "jon", "Plays": 5120, "UserId": "…" }],
   "People": [{ "Id": "…", "Name": "jon" }] }`.
5. **`POST /Imports/plex/Preview`** with the body `{ "ServerId": "…", "Pairs": [{ "AccountId": 1, "UserId": "…" }] }`
   — accounts not listed are left out — then Commit and Undo as for any import. One import for everyone, like Playback
   Reporting's.

**`POST /Imports/Plex/SignOut`** forgets the sign-in and what was read with it, and ends it at Plex. Each play is one
finished viewing on its date, credited its running time and `Estimated` (Plex keeps no seconds). Films and episodes are
matched by the IMDb, TMDb and TVDB ids Plex has for them; one deleted from Plex since, by title and year. Music and
other plays are left out, and the report's `Notes` say how many.

`GET /Imports` lists the caller's imports that went ahead, undone ones included (admins: `All=true` for every one). A
preview nobody imports is not listed, and is cleared after a day: show it again to import it. `GET /Imports/Sources`
says which sources can be used here and now.

**The CSV:** a header row, then one row per viewing. Columns, any order, case-insensitive:

| Column | |
|---|---|
| `date` | Required. `2024-03-08` (read as midday UTC) or a full date and time with offset |
| `type` | `movie` (the default), `episode`, `audio`, `audiobook` |
| `title` | The film's title, or the episode's |
| `year` | For films |
| `tmdb`, `imdb`, `tvdb` | Provider ids. For an episode, the **series'** ids |
| `series`, `season`, `episode` | For episodes |
| `seconds` | Time actually watched, if known |
| `completed` | `yes` (the default) or `no` |

### The app's own data (design §16)

#### Documents: one person's, and the household's

`/Store/…` is the signed-in person's; `/Household/…` is shared by everyone signed in to the server. The same five
calls on each:

| | |
|---|---|
| `GET /Store?Prefix=quiz-` | The keys there: `{ "Items": [{ "Key", "Version", "Bytes", "UpdatedAt" }] }` |
| `GET /Store/{key}` | `{ "Key", "Version", "Value", "Deleted": false, "UpdatedAt", "UpdatedBy" }`, with an `ETag` of the version. 404 if none |
| `PUT /Store/{key}?IfVersion=3` | Writes the body (any JSON, up to 1 MB) **only if the document is still version 3** — or `IfVersion=0` to create. `If-Match: "3"` works too. Answers the new document |
| `DELETE /Store/{key}?IfVersion=4` | Deletes it, on the same condition. A marker stays, so other devices hear of it |
| `GET /Store/Changes?Since=<token>` | `{ "Changed": [Document], "Next", "More", "Resync" }` — every document changed since the token, deletions as `Deleted: true` |

- **A clash answers 412** with `{ "Detail", "Current": Document }`: someone else wrote since you read. Merge with your
  own rules and write again naming `Current.Version`. The server never merges — the rules stay in the app.
- A write that names no version answers **428**.
- Keys are 1–128 letters, digits, `.` `_` `:` `-`. At most 5,000 documents and 20 MB a person.
- Admins may pass `UserId` to `/Store`.

**Agreed keys in the household store**, so every app finds the same things:

| Key | What |
|---|---|
| `quiz-round:{itemId}` | A quiz round built for an item, for any device to play — including those without Apple Intelligence |
| `chapters:{itemId}` | Names for an item's unnamed chapters, made once |

#### Quiz results and the household leaderboard

| | |
|---|---|
| `POST /Quiz/Scores` | `{ "Scores": [{ "ScoreId", "ItemId", "ItemName", "SeriesId", "SeriesName", "Season", "Episode", "Score", "OutOf", "CompletedAt" }] }` — finished quizzes, at most 500 a request. `ScoreId` is yours; posting one twice is harmless. Answers `{ "Added" }` |
| `GET` / `PUT /Quiz/Sharing` | `{ "Shares": true }` — whether this person's results may be shown to the rest of the household. **Off until they say so** |
| `GET /Quiz/Leaderboard?SeriesId=…` | `{ "Items": [{ "UserId", "Name", "IsYou", "Quizzes", "RightAnswers", "Questions", "Perfect", "LastPlayed" }] }` — the caller always, and everyone who shares, best first. `SeriesId` or `ItemId` for one programme; neither for everything |

#### Learned skip segments

| | |
|---|---|
| `POST /Segments` | `{ "Segments": [{ "ItemId", "Kind": "Intro", "StartSeconds": 62, "EndSeconds": 121, "Source": "learned" }] }`. Kinds: `Intro`, `Outro`, `Recap`, `Preview`, `Commercial`; one of each per item. Answers `{ "Saved", "Published", "Refused": [{ "ItemId", "Kind", "StartSeconds", "EndSeconds", "Reason" }] }` |
| `GET /Items/{itemId}/Segments` | The segments learned for an item |
| `DELETE /Items/{itemId}/Segments?Kind=Intro` | Admin only. Jellyfin's copy goes too |

Saved segments are published to Jellyfin through the plugin's segment provider, so **every app on the server** shows
the Skip button (Jellyfin's own `GET /MediaSegments/{itemId}`). Jellyfin adds a provider's segments only to an item
that has none from another provider yet — learned intros fill gaps, they do not override a chapter-name provider.

**Learned guesses that cannot be right are refused** (from release 0.13.0), by JellyMold's own rule. A segment whose
`Source` is `learned` is refused when:

- it is an `Intro` or `Outro` and the item's own chapters are **a grid**. Leave out the last chapter, and then the
  run of chapters at the end shorter than the interval (the upper median of the others) by more than 10 seconds: the
  clock's remainder, however many chapters it runs to. Of what is left, at least three, three quarters within 10
  seconds of their median. Such a file is chaptered by the clock (*Yellowjackets*, a mark every ten minutes, then two
  short ones), so a chapter the same length every episode says nothing about where the titles or the credits are.
  `Reason: "chapterGrid"`. *The short chapters at the end are set aside from the release after 0.13.0; in 0.13.0 only
  the last was, and the real Yellowjackets files passed.*
- it is an `Intro` longer than **180 seconds**. `Reason: "tooLong"`.

A refused segment is left out and listed in `Refused`; **the rest of the batch is kept**. Anything malformed (an unknown
kind, an item not here, times that do not run forwards within the item) still refuses the whole batch with **400**, as
before. Segments from any other `Source`, or none, are not judged. *Release 0.12 and earlier kept every one.*

On first starting 0.13.0, the plugin removes, once, the learned intros and credits already kept that the same rule
refuses, has Jellyfin drop its copies of them, and logs each one (item, kind, start and end). Every other segment stays.

### Black bars (design §16 idea 11)

The black bars built into a file's picture — a widescreen film stored in a 16:9 frame, as on Blu-ray — so an app opens
it already cropped. Listed in `/Info`'s `Features` as `pictureCrop`.

| | |
|---|---|
| `GET /Items/{itemId}/PictureCrop?MediaSourceId=…` | The bars of one of the item's files: the version named, or its first. **404** until it has been measured; the item is then measured ahead of everything else, so it is usually ready by the next play |
| `POST /Items/{itemId}/PictureCrop` | An app's own finding, for a file not measured yet: `{ "MediaSourceId", "Width", "Height", "Top", "Bottom", "Left", "Right" }` (`MediaSourceId` optional), in whatever frame the app measured in — the picture it decoded, or shares of 10000. Kept in the file's own frame. Answers what is now given for the file. **400** for bars that leave under half the frame |
| `DELETE /Items/{itemId}/PictureCrop` | Admin only. Forgets what was measured and reported for the item, and measures it again |

```json
{ "ItemId": "…", "MediaSourceId": "…", "Width": 1920, "Height": 1080,
  "Top": 138, "Bottom": 138, "Left": 0, "Right": 0, "MeasuredAt": "2026-11-07T23:26:33Z", "Source": "server" }
```

- **The bars are raw**, in pixels of the frame `Width` × `Height` as it is decoded (1920 × 1080, never the 1088 some
  files are coded at). They are not a crop rectangle and have no safety margin: crop symmetrically and add your own.
  For a file with non-square pixels (a DVD's 720 × 576), they are stored pixels: use them as shares of `Width` and
  `Height`.
- **All zeros** means measured, with no bars. Bars under 2% of the frame are given as 0.
- **`Source`** is `server` when the plugin measured it, or `app` when it is an app's report the plugin has not yet
  replaced. The plugin's measurement always wins; two reports of a file keep the smaller bar on each side, so a second
  opinion only ever crops less.
- **How it is measured:** one keyframe at each of 8 points from 5% to 90% of the running time. If
  three quarters of the points showing a picture agree on the bars, those bars are used. If not, 8 more points are
  taken between the first ones, and three quarters of all 16 must agree. If they still do not, the shape changes
  through the file on purpose, and it is given as all zeros: not cropped. A point showing a taller picture than the
  majority is looked at again 30 seconds either side; if the taller picture is still there (an IMAX sequence) the
  bars are its, so nothing in it is cut, and if not (a title card) it is ignored. A black frame is left out, and so
  is a dark one whose bars are not the same at both ends (a deep-sea shot reads as 650 rows at the top and none at the
  bottom): real bars are even. Each file
  is measured once, and again if it is replaced; files measured by an earlier release are measured again.
- **When:** a few minutes after a file is added, at once when an app asks for one not measured yet, and the rest of the
  library for up to two hours a night. Admins can switch it off on the settings page; reports are still kept and given.

### Ratings (design §16 idea 13)

A film's or series' ratings from other sites, fetched from MDBList with the server owner's own key. Listed in `/Info`'s
`Features` as `ratings` **only while the server has an MDBList key that MDBList has accepted**, so an app should offer
these sources only where the feature is listed.

| | |
|---|---|
| `GET /Items/{itemId}/Ratings` | A film's or series' ratings. **404** until it has been fetched: it is then fetched ahead of everything else, usually within seconds. Also **404**, saying why, for a title with no TMDb, TheTVDB or IMDb id, and for anything that is not a film or series |

```json
{ "ItemId": "…", "FetchedAt": "2026-11-19T20:57:09Z",
  "Ratings": [ { "Source": "imdb", "Value": 9.4, "Votes": 238036 }, { "Source": "letterboxd", "Value": 4.6, "Votes": 73986 },
               { "Source": "tmdb", "Value": 8.6, "Votes": 1326 }, { "Source": "trakt", "Value": 91, "Votes": 4095 } ] }
```

- **Each value is on its source's own scale**, as the source shows it: `imdb`, `tmdb` and `myAnimeList` out of 10;
  `letterboxd` out of 5; `tomatoes` (the Tomatometer), `tomatoesAudience` and `trakt` as percentages; `metacritic`
  out of 100; `rogerEbert` in stars out of 4. MDBList itself gives TMDb out of 100 and Letterboxd out of 10; the plugin
  converts them back.
- **Only sources with a value are listed.** An empty `Ratings` means MDBList knows the title and has no ratings for it.
- **Jellyfin's own two** (`CommunityRating`, `CriticRating`) are not repeated here: read them from the item as usual.
- **When:** a few minutes after a title is added, at once when an app asks for one not fetched yet, and the rest of the
  library nightly; each title again a month later. A hundred titles go in one request, and the plugin uses at most half
  the key's daily allowance. Episodes are not rated (per-episode ratings are a paid MDBList feature).

### Reviews (design §16 idea 17)

Each person's own ratings of films, episodes, seasons and series, with a few words if they like: private to them, kept on their
own server whatever device or app they use next, and in their export. Listed in `/Info`'s `Features` as `reviews`. Not
the **Ratings** above, which are other sites'.

| | |
|---|---|
| `GET /Items/{itemId}/Review` | The caller's review of an item. **404** when there is none. Works for items gone from the library. Admins may pass `UserId` |
| `PUT /Items/{itemId}/Review` | Rates it, or rates it again: `{ "Rating": 7, "Text": "…", "RatedAt": "2026-11-30T21:04:00Z" }`. Answers the review as the server now holds it |
| `DELETE /Items/{itemId}/Review?RatedAt=…` | Deletes it. Answers the review as the server now holds it: deleted, or rated again since. **404** when there was never one |
| `GET /Reviews?Since=<token>&Limit=500` | Every review changed since the token, deletions included, in the style of `/Store/Changes`. Admins may pass `UserId` |

```json
{ "ItemId": "…", "Rating": 7, "Text": "Still holds up.", "RatedAt": "2026-11-30T21:04:00Z",
  "UpdatedAt": "2026-11-30T21:04:02Z", "Deleted": false, "Item": ItemRef }
```

- **`Rating`** is 1 to 10, half stars × 2: 7 is ★★★½, 10 is five stars, 1 is half a star. It is Trakt's scale, so the
  same number goes to Trakt. **400** for anything else, or for none.
- **`Text`** is optional, and **one paragraph**: each line break becomes a space (unless one is there already), then
  it is trimmed; empty is none. At most `/Info`'s **`Reviews.TextCharacters`** characters as a person counts them (an
  emoji with a skin tone is one, as Swift's `String.count` has it): 100,000 from release 0.15.0, so a review brought in
  from Letterboxd is kept whole; 700 before it. **400** when longer. JellyMold lets a person type 700, and shows no more
  than that of a longer review. **Words cut short by JellyMold, sent back, keep the whole words held**: the same rating
  and `RatedAt` with words that are the start of the ones held, perhaps ending in `…`; or, from release 0.15.1, a newer
  `RatedAt` — new stars from a device that holds only the start of a long review — when the words held are longer than
  700 characters and the words sent are their start ending in `…`, or exactly their first 700 characters (what JellyMold
  kept before 0.15.0). The new stars and `RatedAt` are taken; the answer has the whole words. *Release 0.10.0 took 280 and kept line breaks,
  and says no number: it refuses longer words with a 400, the rating with them.*
- **`RatedAt`** is when the person rated it, by their device's clock, in UTC; the server's time when it is left out.
  **The latest rating wins**, by `RatedAt`, not by which device reaches the server first: a rating older than the one
  held, or than the person's deletion of it, changes nothing, and the answer is the newer one for the app to take. No
  version to name and no 412, unlike `/Store`: each review has one author. **400** for a time more than ten minutes
  ahead of the server's clock, or before 1990.
- **A `PUT` replaces the review whole**: send the words again to keep them. The same review sent twice is no change.
- **What can be rated**: a film, an episode, a season or a series as a whole, that the caller can see. A song, a book
  or a home video: **400**, saying why. *Seasons from release 0.13.0 (`seasonReviews`); before it, a season was a 400.* An item that is not here, or that the caller cannot see: **404**, except one they
  have already rated or watched, which can still be rated from what was kept of it after it has gone.
- **`Item`** is what the item was (an `ItemRef` with `Type` `Movie`, `Episode`, `Season` or `Series`), kept so a
  review reads well after the item has gone; `InLibrary` is false and `RemovedAt` set then. A season's has `Name`
  ("Season 1", "Specials"), `SeriesId`, `SeriesName`, `SeasonNumber`, `ProviderIds` (its own, such as a TVDB season id)
  and `SeriesProviderIds` (the show's).
- **A season is never a viewing.** Rating one counts nothing as watched: not in `/Summary`, `/Films`, `/Series`, the
  streaks or the stats page. It is in the export as a review.
- **One review a title** (from release 0.11.0): a review is found by the title's provider ids, whichever copy of it, or
  server, it was rated on. `GET` of this library's copy finds a review the person made of the same title elsewhere
  (sent with `POST /Reviews`, [below](#a-persons-record-from-other-servers-design-7a)) or of an earlier copy, and the
  next rating of it moves the review onto this copy: **its `ItemId` changes**, and the feed says so. Match reviews by the
  item's provider ids, not by `ItemId`. *Release 0.10 kept a review a copy: rating a better rip again made a second.*
- **Deleting** leaves a marker, its rating and words cleared, so the person's other devices hear of it:
  `{ "ItemId", "Deleted": true, "RatedAt", "UpdatedAt", "Item" }` (null fields are left out), with `RatedAt` the time of
  the deletion. `DELETE`'s `RatedAt` is when the person deleted it, now when left out: a rating made after it on
  another device stands. Deleting twice is harmless. A deleted review answers 404 to `GET`; rating it again brings it
  back.
- **The change feed**: no `Since` the first time, for every review (deletions too), in pages. **`More: true`** — call
  again straight away with `Next`. **`Resync: true`** — the token was from another database (a restore): the answer
  starts from the beginning. Keep `Next` for next time.
- **Syncing** a device: send what changed on it (`PUT` or `DELETE`, each with the time the person did it), then read
  `/Reviews?Since=` and take what it gives.
- **Only the person writes their reviews**: an API key, which has no person, gets **400** for `PUT` and `DELETE`.
  Nobody else in the household sees them; an admin can read anyone's with `UserId`, as with the rest of their data.

### A person's record from other servers (design §7a)

A person's ratings and history are theirs, not one server's. Someone who watches on two servers keeps their record on
the one their app prefers, which needs this plugin: the app sends it what they rate and watch elsewhere, so it survives
being signed out of the other server, the item being deleted there, and the same film turning up here later under an
item id of its own. Listed in `/Info`'s `Features` as `reviewsByTitle` and `otherServerHistory` (from release 0.11.0).

**Titles.** Both calls describe what was rated or watched with an **`ItemRef` as the other server gave it** (or as the
app kept it): `Type`, `Name`, `ProductionYear`, `RuntimeSeconds`, `SeriesName`, `SeasonNumber`, `EpisodeNumber`,
`ProviderIds`, `SeriesProviderIds`, and for music `AlbumName` and `Artists`. Its `Id` is the other server's and is never
taken for one of this server's. The plugin decides which item here it is, in this order:

1. **This library's copy**, where the person can see one with the same provider ids — a film or series by its own, an
   episode by its own or by its series' and its season and episode numbers, a season by its own or by its series' and
   its number. Never by name alone.
2. **The title as already kept here** for this person: a copy since gone from the library, or something an import or an
   earlier call named. Any one provider id in common is enough.
3. Otherwise **a new title kept with what the app said** (`Origin: "OtherServer"`, `InLibrary: false`), as an import
   keeps media this library never had.

A film or series needs a `Name`; one with no provider ids is known by its name and year. An episode needs its series (a
name or provider ids) and its season and episode numbers, or provider ids of its own. A season (`Type: "Season"`, from
release 0.13.0) needs its series (a name or provider ids) and its `SeasonNumber`, 0 for Specials, or provider ids of its
own; its `ProviderIds` are the season's, never taken for the show's, and `SeriesProviderIds` are the show's. Its `Name`
is shown as given, "Season 3" or "Specials" when left out. `SeriesId`, the other server's, is ignored.

#### `POST /Reviews`

Ratings of titles from anywhere, at most 200 at a time, each by the rules of `PUT /Items/{itemId}/Review` above: the
latest `RatedAt` wins, words up to `Reviews.TextCharacters` in one paragraph, a deletion leaves a marker.

```json
{ "Reviews": [
    { "Item": { "Type": "Movie", "Name": "Paris, Texas", "ProductionYear": 1984, "ProviderIds": { "Tmdb": "655" } },
      "Rating": 9, "Text": "…", "RatedAt": "2026-11-30T21:04:00Z" },
    { "Item": { … }, "Deleted": true, "RatedAt": "2026-11-30T21:05:00Z" } ] }
```

Answer, in the order sent: `{ "Results": [ { "Result", "Reason", "Review" } ] }`, `Review` being the review as the
server now holds it (as `GET` gives it, a deletion's marker included; left out when there is none).

| `Result` | |
|---|---|
| `Saved` | Kept |
| `Deleted` | The person's review of the title is deleted |
| `Unchanged` | The same review was here already; or, for a deletion, there was none to delete |
| `Older` | A newer rating or deletion of the title is here, and stays: `Review` is it |
| `Rejected` | Not kept. `Reason`: `badItem` (the title says too little, or a `Type` this server does not know), `notRateable` (a song, a book, a home video; a season before release 0.13.0), `badRating` (not 1 to 10, or none), `tooLong` (the words), `inTheFuture` (more than ten minutes ahead), `tooOld` (before 1990) |

**400** for none or more than 200, or an API key.

#### `POST /History/OtherServers`

Entries of one other server's history, at most 500 entries and removals at a time.

```json
{ "Server": { "Id": "<that server's id, 32 hex>", "Name": "Fenwick" },
  "Entries": [ { "Id": "<the entry's id there>", "Item": ItemRef, "Kind": "Played", "Status": "Completed",
                 "StartedAt": "…", "LastActivityAt": "…", "CompletedAt": "…", "FurthestSeconds": 7020,
                 "ActualSeconds": 6900, "WallSeconds": 6900, "CreditedSeconds": 7200, "Estimated": false } ],
  "Removed": ["<an entry's id there that it no longer counts>"] }
```

- **An entry is that server's `HistoryEntry`**, or what the app kept of one. `Kind` is `Played`, `Marked` or
  `Imported`; `Status` `InProgress`, `Completed` or `Abandoned`; `WallSeconds` is the actual seconds when left out.
  The seconds are taken as sent: completion was judged there.
- **A date before 1990 is no date** (send Swift's `distantPast`, `0001-01-01T00:00:00Z`, or leave it out). A tick with
  none is kept as `Undated`: it counts as watched, in no year or day. A missing `StartedAt` is the `LastActivityAt`, and
  a missing `CompletedAt` of a completed entry too.
- **Idempotent by `Server.Id` and the entry's `Id`**: sending an entry again updates it, so an entry that was under way
  there and is finished now is sent again as it stands.
- **`Removed`** — entries that server no longer counts (its `/Changes` `Removed`): they stop counting here too, and are
  kept. Sending one again later brings it back.
- **Never counted twice.** Where this server already has a viewing of the same title by the same person within 12
  hours of it (24 against Jellyfin's own estimated dates), that one counts and the other server's is kept beside it,
  not counted: `Duplicate`. A tick with no date is a `Duplicate` where the person has any viewing of that title here.
- **It counts here.** Entries from other servers are part of the person's history on this server like any other: in
  `/History`, `/Changes`, `/Summary`, `/Films`, `/Series`, streaks, the stats page and the export, with
  `Source: "other-server"` and `Server`. Their played time counts towards streaks and each year's hours as a session.
- **This server's own history is refused** (`Server.Id` is this server's own): **400**. So is an API key, or none, or
  more than 500.
- **Only the person sends their own**, and only if this server records them: `notRecorded` otherwise, as for
  `/ClientSessions`.

Answer: `{ "Results": [ { "Id", "Result", "Reason", "EntryId" } ], "Removed": 2 }` — `EntryId` is this server's id for
the entry (its `HistoryEntry.Id`), and `Removed` how many of `Removed` were here to take back.

| `Result` | |
|---|---|
| `Added` | Kept, and counted |
| `Updated` | Sent before, and changed since |
| `Unchanged` | Sent before, just so |
| `Duplicate` | Kept, not counted: this server already has that viewing |
| `Rejected` | Not kept. `Reason`: `badId` (none, or over 100 characters), `badKind`, `badStatus`, `badItem` (the title says too little), `notRecorded` (this server does not record this person, or this kind of media), `inTheFuture`, `badTimes` (started after its last activity), `implausibleSeconds` (negative, or more than 30 days) |

### Titles outside the library (decided 2026-12-08)

Films and shows the server does not have, found on TMDB, so a person can rate something they watched elsewhere
(`POST /Reviews` takes it by its `ProviderIds`) without Seerr and without a TMDB key in the app. The search goes through
the server's own TMDb metadata provider, the one Jellyfin's *Identify* uses, with the server's key (Jellyfin's own, or
the admin's in the TMDb plugin's settings), in the server's preferred metadata language. It works even where a library
has TMDb turned off. Any signed-in person may search; no admin rights. Nothing is kept. Listed in `/Info`'s `Features`
as `titleSearch` (from release 0.14.0, provisional).

| | |
|---|---|
| `GET /Titles/Search?Term=the%20matrix&Types=Movie,Series&Limit=20` | Films and shows whose names match `Term` |
| `GET /Titles/Series/{tmdbId}/Seasons` | A show's seasons, for rating one: `tmdbId` is a `Series` result's `ProviderIds.Tmdb` |

```json
{ "Items": [
    { "Type": "Series", "Name": "Farscape", "ProductionYear": 1999, "PremiereDate": "1999-03-19T00:00:00.0000000Z",
      "ProviderIds": { "Tmdb": "4271" },
      "ImageUrl": "https://image.tmdb.org/t/p/original/fCJx7cCXKOEkmCVIIyP8qk0Pb7Y.jpg",
      "Overview": "A freak accident during an experimental space mission catapults Astronaut John Crichton…" } ] }
```

- **`Term`** is required: trimmed, then 2 to 200 characters as a person counts them. **400** otherwise, `Detail` saying
  why. **`Types`** is `Movie`, `Series` or both, comma-separated; both when left out; **400** for anything else.
  **`Limit`** is 20 when left out, and held to 1 to 50 (a larger number gives 50; no 400).
- **Every result has `ProviderIds.Tmdb`**; a result TMDB gives without one is left out. Usually it is the only id: TMDB's
  search answers no others. A film and a show may share a TMDb number; `Type` tells them apart.
- **`Type`**, **`Name`** and **`ProviderIds`** are always there. **`ProductionYear`**, **`PremiereDate`** (the
  release or first-air date: a day, at midnight UTC), **`ImageUrl`** (the poster, on TMDB's image server, at the size
  Jellyfin asks for) and **`Overview`** are left out when TMDB has none.
- **Order.** Films and shows are searched at the same time. Each list is in TMDB's own order (its relevance), and the
  two are interleaved rank by rank, a film before a show at the same rank: film 1, show 1, film 2, show 2… Then any
  title whose name is the term itself, ignoring case, accents, spaces and punctuation, is moved to the front, in that
  same order among them. So *farscape* answers the show *Farscape* first, and the documentary film after it.
- **503**, with `Detail`, when TMDB could not be asked: unreachable, too slow (15 seconds), its key refused, or this
  server's TMDb provider not found. The answer is never half of one: if either kind fails, the whole search is a 503.
  Say the search could not be made, rather than that nothing was found; an empty `Items` means TMDB found nothing.
- Jellyfin keeps TMDB's answers an hour, so a repeated search is quick.

```json
{ "Items": [ { "SeasonNumber": 1, "Name": "Season 1", "PremiereDate": "2011-04-17T00:00:00.0000000Z", "EpisodeCount": 10 },
             { "SeasonNumber": 2, "Name": "Season 2", "PremiereDate": "2012-04-01T00:00:00.0000000Z", "EpisodeCount": 10 } ] }
```

- **Seasons** are TMDB's, numbered in its aired order, from 1, in order; **specials (season 0) are left out**. `Name`
  is TMDB's, in the server's metadata language; `PremiereDate` the day the season first aired, at midnight UTC;
  `EpisodeCount` how many episodes TMDB lists for it. Each is left out when TMDB has none (a season announced and not
  yet listed has no `EpisodeCount`). A show TMDB lists with no seasons answers an empty `Items`.
- **404** when TMDB has no show by that id; **400** when the id is not a whole number from 1; **503** when TMDB could
  not be asked, as for the search.
- To rate a season, send `POST /Reviews` with `{ "Type": "Season", "SeriesName": …, "SeasonNumber": …,
  "SeriesProviderIds": { "Tmdb": "1399" } }` ([above](#a-persons-record-from-other-servers-design-7a)).

### Subtitles that keep time, for CarPlay and HomeView (design §16 idea 14)

Jellyfin's HLS stream with subtitles that show on time in players that fetch every address themselves and draw Apple's
subtitles — CarPlay, Apple's HomeView, an Apple TV under AirPlay. Jellyfin's own subtitle pieces are timed for MPEG-TS
video, so with the fMP4 video Apple's players are sent every line shows about ten seconds late. Listed in `/Info`'s
`Features` as `hlsSubtitles`.

**How to use it:** take the `TranscodingUrl` Jellyfin's `PlaybackInfo` gives, swap its leading `/videos/` for
`/JellyMold/v1/Videos/`, keep everything after the `?` as it is, and hand the player that address on the server's own
address (base URL and all). Nothing else changes.

| | |
|---|---|
| `GET /Videos/{itemId}/master.m3u8?…` | **The master playlist.** Exactly the query of Jellyfin's `TranscodingUrl`. Jellyfin's own master for that query, as Jellyfin gives it to the same caller, but for its addresses. `HEAD` too |
| `GET /Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/subtitles.m3u8?SegmentContainer=mp4&PlaySessionId=…&ApiKey=…` | A subtitle playlist, as the master writes it |
| `GET /Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/stream.vtt?StartPositionTicks=…&EndPositionTicks=…&SegmentContainer=mp4&PlaySessionId=…&ApiKey=…` | One piece of it, as the playlist writes it |

```
GET /JellyMold/v1/Videos/d857cf18-e0bb-dd8c-9861-cc749e2bd0b9/master.m3u8?DeviceId=…&MediaSourceId=d857cf18e0bbdd8c9861cc749e2bd0b9&…&SubtitleStreamIndex=4&SegmentContainer=mp4&PlaySessionId=…&ApiKey=…&SubtitleMethod=Hls&…

#EXTM3U
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="ENG Full - English - ASS",DEFAULT=YES,FORCED=NO,AUTOSELECT=YES,URI="d857cf18e0bbdd8c9861cc749e2bd0b9/Subtitles/4/subtitles.m3u8?SegmentContainer=mp4&PlaySessionId=…&ApiKey=…",LANGUAGE="eng"
#EXT-X-STREAM-INF:BANDWIDTH=6901917,AVERAGE-BANDWIDTH=6901917,VIDEO-RANGE=SDR,CODECS="hvc1.1.4.L120.B0,ac-3",RESOLUTION=1920x1080,FRAME-RATE=25,SUBTITLES="subs"
../../../../videos/d857cf18-e0bb-dd8c-9861-cc749e2bd0b9/main.m3u8?DeviceId=…&SegmentContainer=mp4&…&ApiKey=…

#EXTM3U
#EXT-X-TARGETDURATION:6
#EXT-X-VERSION:3
#EXT-X-MEDIA-SEQUENCE:0
#EXT-X-PLAYLIST-TYPE:VOD
#EXTINF:6.000,
stream.vtt?StartPositionTicks=0&EndPositionTicks=60000000&SegmentContainer=mp4&PlaySessionId=…&ApiKey=…
…
#EXT-X-ENDLIST

WEBVTT
X-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:00:00.000

00:00:39.170 --> 00:00:45.360
A hundred years ago there were
```

- **The master's addresses.** Each `EXT-X-MEDIA:TYPE=SUBTITLES` rendition's `URI` is the plugin's subtitle playlist,
  relative (`{mediaSourceId}/Subtitles/{index}/subtitles.m3u8?SegmentContainer=…&PlaySessionId=…&ApiKey=…`), for every
  text subtitle track Jellyfin lists, with Jellyfin's own names, flags and languages. Every other relative address — the video
  playlists, trickplay — becomes `../../../../videos/{itemId}/…`, which from the master reaches Jellyfin's own, its query
  untouched. Absolute addresses are left alone. All of it resolves under whatever address the master was fetched from,
  so it holds behind a base URL or a reverse proxy.
- **Signing in from the address alone**: the `ApiKey` already in `TranscodingUrl` (Jellyfin 10.10 writes `api_key`, which
  it also reads), or the usual header. **401** without either. The subtitle playlist and pieces carry the caller's token
  as `ApiKey`, which both Jellyfin 10.10 and 12 read. Whatever else Jellyfin's own master answers (404, 500…) is passed
  on as it is.
- **The subtitle playlist** cuts the video's running time into **6-second pieces**, the last one shorter
  (`#EXT-X-TARGETDURATION:6`), the whole list at once and closed.
- **Each piece** is `text/vtt`. Its second line is the timing line, set for the video's container:
  **`X-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:00:00.000` for `SegmentContainer=mp4`** (fMP4), and `MPEGTS:900000` for anything
  else, or none — as Jellyfin's own fix (PR #17299) does. Cues are at their times in the film, from Jellyfin's own
  subtitle encoder: each in the piece it starts in, and on Jellyfin 12 also in any piece it runs on into. The container
  and play session are the ones on the master's video lines, else the master request's.
- **On Jellyfin 10.10, fMP4 video begun mid-film** (a resume, or a jump far enough that Jellyfin starts its video
  again) has its clock at zero where it began, not at the start of the film. There the timing line says where:
  `X-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:05:05.000` for video begun at 5:05. The plugin reads it from Jellyfin's video job
  for the play session, and **a piece can take a few seconds** when the car asks for it just before the video that
  makes Jellyfin begin again (2.5 s measured; 8 s at most, for a piece no video will be played from). Jellyfin 12 and
  MPEG-TS keep the film's own time, and their pieces are as above. Nothing for an app to do: the master's addresses
  carry the play session.
- **The item must be one the caller can see**, as on Jellyfin's own subtitle playlist: **404** otherwise, and for a
  version or a text subtitle track that is not there. **400** for a piece that ends before it starts or is longer than
  ten minutes. Picture-based subtitle tracks are never listed: Jellyfin burns them into the picture instead.

### `GET /Home?Limit=16`

The home screen in one request: `{ "ContinueWatching": [BaseItemDto], "NextUp": [BaseItemDto], "Latest": [{ "Library":
BaseItemDto, "Items": [BaseItemDto] }] }`. The items are **Jellyfin's own item objects**, exactly as its endpoints give
them, with `ProviderIds`, `UserData` and images — read them with the code that reads Jellyfin.

### `GET /RemoteAccess`

How this server is reached from outside its LAN (design §19, decision 33): Jellyfin's network settings, and the server's
own networks, which an app cannot see from outside. For an app's remote access settings, and for telling a person why a
route does not work. Any signed-in person may ask, and an API key; nothing in it is about anyone's account. Read from the
settings and the system each time, so it is current.

```json
{
  "RemoteAccessEnabled": true,
  "RemoteAddressFilter": "allow",
  "LanNetworks": ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"],
  "PublishedAddresses": [ { "For": "external", "Address": "https://jellyfin.example.com" } ],
  "BaseUrl": "/jellyfin",
  "LocalNetworks": [ { "Network": "192.168.4.0/24", "Address": "192.168.4.126", "Interface": "eth0" } ],
  "Tailscale": { "Address": "100.101.102.103", "HostName": "jrdisk.tail1234.ts.net", "Userspace": true },
  "InContainer": false
}
```

`RemoteAddressFilter`, `BaseUrl`, `Tailscale` and `Tailscale.HostName` are left out when they have no value.

- **`RemoteAccessEnabled`** — Jellyfin's *Allow remote connections to this server* (Dashboard › Networking). When it is
  false, Jellyfin refuses every request from an address outside `LanNetworks` with **503 and an empty body**, signing in
  included. A request to one of this plugin's endpoints with no sign-in gets 401 instead. Read this at home and keep it:
  away from home, with remote connections off, the app cannot ask.
- **`RemoteAddressFilter`** — `allow` or `block` when Jellyfin's *Remote IP address filter* is in use. With `allow`, only
  the addresses it lists can connect from outside the LAN; with `block`, those it lists cannot. A refused request gets
  the same 503 with an empty body. The addresses in the filter are not given.
- **`LanNetworks`** — the networks Jellyfin counts as its LAN, which it lets in with remote connections off: the *LAN
  networks* setting, or, where that is empty, the private ranges (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, and
  `fec0::/10` and `fc00::/7` where IPv6 is on). An address the setting excludes with `!` is not listed.
  - **Tailscale addresses (`100.64.0.0/10`) are not private**, so with remote connections off, Jellyfin refuses an app
    that reaches the server's own Tailscale address, unless `LanNetworks` covers the app's Tailscale address.
  - A request that comes through a Tailscale subnet router, or a WireGuard server on the LAN that translates addresses
    (wg-easy does), arrives from that device's LAN address and is let in.
- **`PublishedAddresses`** — Jellyfin's published server addresses, each with the clients it is given to (`For`): `all`,
  `external` (clients outside the LAN), `internal` (clients on it), a network (`100.64.0.0/10`), or an interface's name.
  `Address` is as the admin wrote it, without a trailing slash: usually a whole address; a host alone (`jrdisk`) is one
  Jellyfin completes with its own scheme, port and base URL.
  - One given when Jellyfin starts, by `JELLYFIN_PublishedServerUrl` or `--published-server-url` (common in Docker),
    replaces the setting's list, and is given here as one entry for `all`.
  - Jellyfin ignores the whole list when one entry is not `for=address` with a single `=`, so the list here is empty then.
- **`BaseUrl`** — Networking › *Base URL*, starting with `/`. Every address on the server starts with it.
- **`LocalNetworks`** — each IPv4 network the server has an address on, with that address and the interface's name.
  Left out: loopback, link-local addresses, the Tailscale range, and bridges to containers and virtual machines on the
  same computer (Docker's `docker0`, `br-…` and `veth…`; libvirt, LXC and the like; on macOS, `bridge100` and up). A
  WireGuard configuration reaches the server when its `AllowedIPs` cover one of these `Address`es.
- **`Tailscale`** — the server's own address on a tailnet, where Tailscale runs on the same computer. Companion asks
  Tailscale itself first, through the socket Tailscale's own `tailscale status` uses (Linux, a Synology or QNAP, and the
  open-source tailscaled on macOS). That finds it on a Synology, where Tailscale usually has no network interface. Where
  no Tailscale answers, Companion looks on the interfaces for an IPv4 address in `100.64.0.0/10` on Tailscale's
  interface, or on an interface holding that one address, as Tailscale's apps for macOS and Windows have. Absent when
  Tailscale is not connected or not on this computer; the server may still be reached through a subnet router.
  - **`HostName`** — its MagicDNS name. Tailscale gives it when asked. Found on an interface, it is given only when the
    server's own resolver answers for it (the server uses Tailscale's DNS), so it is often absent then.
  - **`Userspace`** (from release 0.18.1) — true when Tailscale has no network interface on the server: its
    userspace mode, how it runs on a Synology under DSM 7 until an admin runs Tailscale's `configure-host` step as root.
    The server still answers over the tailnet. Jellyfin may then see visitors over Tailscale as coming from the server
    itself, which it always counts as local; that is not tested, so do not tell a person it is so.
  - Where Jellyfin may not read Tailscale's socket, Companion writes why in Jellyfin's log, once, and looks on the
    interfaces instead, which on a Synology find nothing.
- **`InContainer`** — Jellyfin runs in a container (Docker, Podman, Kubernetes, LXC). Then `LocalNetworks` and
  `Tailscale` describe the container. A container on Docker's own network shows that network (`172.17.0.0/16`, say) and
  no Tailscale, whatever the computer has; one that shares the computer's network (Docker's `host` network, Synology's
  *Use the same network as Docker Host*) shows the computer's.

Jellyfin also answers 503 for a few seconds while it starts.

### The stats page on the web (design §16 idea 12)

Not part of the API, but an app can link to it: **`/JellyMold/Stats`** on the server's address (with any base URL
before it), a page in any browser showing the signed-in person's stats as JellyMold lays them out, from the endpoints
above. Open to anyone, holding no data; it signs in with the browser's Jellyfin sign-in to the same server, or its own
form. Admins can choose whose stats to see. It shows this server's history only. `GET /Info` lists `statsPage` among
its `Features` where the plugin serves it.

### Admin only

- `GET /Admin/Status` — recording or not, any problem in plain words, database size and counts, backups, people, and
  black bars (`PictureCrop`: switched on or not, any problem, how many are waiting, and how many files are measured).
- `POST /Admin/Backups` — back up now.
