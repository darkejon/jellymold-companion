# JellyMold Companion — design

Phase 0 of the brief, `docs/brief.md` (copied from the app repository). Written 2026-10-30; decisions
recorded the same day in §19.

---

## The shape of it, on one page

A Jellyfin server plugin that hears every playback on the server — whichever app is playing, and films,
episodes, music and audiobooks alike — and writes it down in its own database, per person, for good. Each
record carries a copy of what the item *was* (title, series, episode, album, artist, running time, provider
ids), so it outlives the file being deleted.

**Three levels of record.**

| | What it is | Example |
|---|---|---|
| **Event** | Something Jellyfin said, when it said it | *21:14:05 — paused at 23:10, iPhone* |
| **Session** | One continuous play | *Tuesday, 25 minutes of episode 3, ended when the app vanished* |
| **Viewing** | What a person means by "I watched it" | *Tuesday's 25 minutes and Wednesday's 20 — episode 3, watched* |

**What counts.**

- **Actual time** is media time that moved forward while playing. Pauses, seeks, buffering and an app
  that vanished mid-episode add nothing.
- **Watched** means the furthest point reached the server's threshold — 90% of the running time unless an
  admin changed it. Reaching it **credits** the whole running time. Anything else — unfinished, or ticked
  watched — is credited only the time actually watched. A tick still counts as watched; it just adds no time.
- **History imported at install is the one exception**: it sets the baseline, so each item watched before
  the plugin existed is credited its running time. From then on, time grows only from actual watching.
- **Watching again is a second viewing.** Three times through a film is three viewings; a song on repeat is
  a listen each time round.

**Who can read it.** Every user reads their own history with an ordinary token; admins read everyone's.

**What it never does.** Delete history. Records survive the media going, plugin upgrades (migrations only
ever add), and a damaged disk (nightly backups). There is no user-facing delete; there is export.

**On top of the record**, the stats page in one request instead of every played item from every server,
a change feed so the app's cached copy updates by deltas, and an endpoint for watching done offline.

---

## 1. What exists already, and why build this

Read from each project's source on 2026-10-30.

| | What it keeps | Readable by a non-admin? | Survives deletion? |
|---|---|---|---|
| **Jellyfin's own watch state** | Played, play count, last played, position — one of each per item | Yes, but only through an item that still exists | The data does; the API hides it |
| **Jellyfin's activity log** | "X is playing Y" lines | No (admin only) | Kept 30 days |
| **Playback Reporting** (plugin) | One row per play of 20 s or more, wall-clock seconds, the item's name as text | No (admin only since v16) | Yes, as a name — but trimmed after 3 months by default |
| **Jellystat** (separate server) | Polls sessions, imports Playback Reporting | One dashboard login, not per user | Yes |
| **Streamystats** (separate server, by Streamyfin's author) | Polls sessions | Yes, per user | Yes, and re-attaches history to a re-added item by provider ids — the same idea as §7 |
| **StarTrack, AchievementBadges** (plugins) | A hand-kept diary; badges | Yes | Not playback |

**Nothing inside Jellyfin keeps a permanent, per-play, per-user history that a non-admin can read.** The
closest is Streamystats, which is a second server to run beside Jellyfin rather than a plugin, and which an
app cannot reach with a Jellyfin sign-in. The case for building is three properties together: permanent,
per person (admin or not), and readable by an app with an ordinary sign-in.

---

## 2. How it sits inside Jellyfin

| Piece | Job |
|---|---|
| `Plugin` | What Jellyfin loads. Owns the settings and serves the dashboard page. |
| `ServiceRegistrator` | Tells Jellyfin's dependency container about everything below. |
| `PlaybackListener` | Event consumers for playback, sessions and users, and a hosted service for the user-data and library events that have no consumer form. Turns each into a small message on a queue and returns at once. |
| `Recorder` | **The one writer.** Takes messages off the queue in order and applies them: opens, updates and closes sessions; assembles viewings; writes events. |
| `HistoryStore` | The SQLite database: schema, migrations, reads, writes. |
| `Sweeper` | Finishes sessions nothing finished: a stop Jellyfin never sent, a server restart mid-play. |
| `BackupTask` | A Jellyfin scheduled task (visible under Dashboard → Scheduled Tasks): nightly copy, keeps a few. |
| `Importers` | One per source, each producing a *preview* and then a *commit*. |
| Controllers | The HTTP API under `/JellyMold/v1`. |

**How it listens.** Jellyfin 10.10 offers two ways to hear playback, and they behave differently:

- **Event consumers** (`IEventConsumer<T>`), for start, progress, stop, session ended and user deleted.
  Jellyfin awaits them inside the client's own request and catches anything they throw — so one client's
  start, progress and stop reach the plugin **in order**, and a fault in the plugin cannot break playback.
- **Plain events**, for *user data saved* and *item removed*, which have no consumer form. The progress
  and start events also exist in this form, but Jellyfin fires those on background tasks in no guaranteed
  order (a stop can arrive before its start), and an exception in a progress handler fails the client's
  request. So: consumers wherever they exist, plain events only where they do not, every handler wrapped.

**Why one writer, off Jellyfin's thread.** A consumer runs inside the client's HTTP request, so database
work there would slow every client's progress report. The listener only drops a message on a queue and
returns; a single writer takes them off in order. That makes *the order events happened* the *order they
are written*, which is what the counting rules depend on. A bug in the plugin must cost a record, never a
playback.

**Everything Jellyfin-specific goes through one adapter** (`IJellyfinHost`: look up an item, a user, the
server's resume settings). The counting rules, the database and the API never touch Jellyfin types
directly, which makes them testable without a server and makes 10.11 (§14) a change to one file.

---

## 3. The record

SQLite, one file, timestamps as UTC milliseconds. Ids are Jellyfin's 32-character GUIDs (the form its API
returns). Names in `code` are the column names the build will use.

### `users`

| Column | |
|---|---|
| `user_id` | Jellyfin user id |
| `name` | Latest known name — kept after the user is deleted |
| `recording_since` | When live recording began for this person: **the cutover** (§8). Null when not recorded. |
| `deleted_at` | When Jellyfin deleted the account, if it has |

### `media` — the snapshot that outlives the file

One row per item ever played or imported, refreshed whenever the item is seen again and frozen when it
leaves the library.

| Column | |
|---|---|
| `item_id` | Jellyfin item id |
| `kind` | `Movie`, `Episode`, `Video`, `Audio` (a music track), `AudioBook` — and `Series`, a series as a whole, and `Season` (from 0.13.0), kept only for a review of them (§16 idea 17) |
| `name`, `original_title`, `production_year`, `premiere_date` | |
| `runtime_ticks` | Running time as last known |
| `series_id`, `series_name`, `season_id`, `season_name`, `season_number`, `episode_number`, `episode_number_end` | For episodes |
| `album_id`, `album_name`, `artists`, `album_artists`, `track_number`, `disc_number` | For music, and for audiobooks, which Jellyfin describes in the same terms (the book as the album, the author as the artist) |
| `provider_ids`, `series_provider_ids` | JSON, exactly as Jellyfin holds them (`{"Tmdb":"…","Imdb":"tt…","Tvdb":"…"}`) |
| `library_id`, `library_name` | Which library it was in |
| `first_seen_at`, `updated_at` | |
| `removed_at` | *Deleted from the library on…* Null while it is there. |
| `origin` | Null for this library's own; `import` for media only an import named (§8.1); `elsewhere` for a title known only from another server, through the person's app (§7a). Such an item's id is made from its provider ids, so the same title always gets the same one |

### `media_keys`

Every cross-server name an item answers to: `tmdb:603`, `imdb:tt0133093`, for an episode
`tvdb-series:73244|s03e07`, for a season `tvdb-series:73244|s03` and its own `tvdb-season:…`, and for a track its MusicBrainz id where there is one, otherwise artist, album
and title together. Used to recognise the same media under a new item id (a re-rip, a re-added
library), to match imports, and to never count a viewing twice. The app does its own merging from the
provider ids each record carries, as it does today; these keys are the plugin's own.

### `sessions` — one continuous play

| Column | |
|---|---|
| `session_id` | Ours |
| `user_id`, `item_id` | |
| `viewing_id` | The viewing it belongs to. Null for a short play that joined nothing (§5.5). |
| `source` | `live`, `client` (reported by an app after watching offline), or an import |
| `jf_session_id`, `play_session_id` | Jellyfin's session (per device and app) and the play's own id, when the client sends one |
| `client`, `client_version`, `device_name`, `device_id`, `play_method`, `media_source_id` | |
| `started_at`, `ended_at`, `last_seen_at`, `received_at` | `received_at` differs from `started_at` for watching reported later |
| `start_position`, `end_position`, `furthest_position` | Ticks |
| `runtime_ticks` | Running time at the time — the completion maths uses this, not today's value |
| `actual_seconds` | Media time advanced at normal play (§5.1) |
| `wall_seconds` | Real time spent playing (not paused) |
| `paused_seconds`, `seek_count` | |
| `playback_rate` | Only for client sessions, which can say. Jellyfin's own reports carry no speed at all. |
| `end_reason` | `stopped`, `replaced` (another item started on the same device), `idle` (Jellyfin's idle timer closed it), `session-ended` (the app's connection to Jellyfin ended mid-play), `restart` (the server went down mid-play), `swept`, `client` |

### `viewings` — "I watched it"

For music and audiobooks the same record is a *listen*; the API calls both an entry in the history. The
table keeps one name because the rules are the same.

| Column | |
|---|---|
| `viewing_id` | |
| `user_id`, `item_id` | Latest item id; `media_keys` carry it across a re-rip |
| `kind` | `played`, `marked` (ticked watched without playing), `imported` |
| `source` | `live`, `client`, `jellyfin`, `playback-reporting`, `trakt`, `simkl`, `letterboxd`, `trakt-export`, `csv`, `other-server` (§7a) |
| `import_id` | Which import added it, so the import can be undone |
| `status` | `in-progress`, `completed`, `abandoned`, `retracted` (a mistaken mark undone at once — §6.4), `undone` (its import was undone) |
| `started_at`, `last_activity_at`, `completed_at` | |
| `completed_by` | `position`, `mark`, `import` |
| `furthest_position`, `runtime_ticks` | |
| `actual_seconds`, `wall_seconds` | Sum of its sessions |
| `credited_seconds` | §5.3 |
| `estimated` | True where the source gave no real durations (Jellyfin's own watch state, Trakt) |
| `play_count_noted` | Jellyfin's play count at import, kept as information |
| `superseded_by` | Set when another source's record of the same viewing wins (§8.1). Kept, not counted. |

### `events` — the raw log

| Column | |
|---|---|
| `at`, `user_id`, `item_id`, `session_id`, `kind`, `position`, `detail` (JSON) | |

Kinds: `start`, `pause`, `resume`, `seek`, `stop`, `idle-stop`, `reopened`, `session-ended`, `replaced`, `orphan-stop` (a stop with no
play before it), `played-flag-on`, `played-flag-off`, `resumable-on`, `resumable-off`, `item-removed`,
`user-deleted`, `user-removed` (what went, not whose: decision 35), `import-committed`, `import-undone`, `plugin-started`. **Kept for good**: about eight per
session, small.

### `progress_samples` — kept 30 days

Every progress report from the client: `session_id`, `at`, `position`, `paused`. About 360 an hour of playback,
which is the one table big enough to matter (§10.5), and the one nobody needs after a month: the session
already holds what the samples added up to. Retention is a setting; *forever* is allowed.

### `imports`, `tombstones`, `meta`

`imports` — one row per import: source, user (or server-wide), when previewed, committed, undone, and what
it added. `tombstones` — ids removed from the change feed by an undone import (§9.4). `meta` — the
database's own identity (`db_id`, regenerated on a restore), the change counter, when it was created and by
which plugin version, and when the one-off cleanup of bad learned segments ran (`bad_learned_segments_cleaned_at`,
§19, 27).

### `other_servers` (added 2026-11-30, §7a)

Each other server a person's app has sent history from: its id, and its name as last told, so an entry can say where
it was watched. The entries themselves are `viewings`, `source` `other-server`, their `source_key` the server's id and
the entry's own id there.

### `reviews` — a person's ratings (added 2026-11-30, §16 idea 17)

One row a person a title they rated (one a person an item, until 0.11.0: §7a): `rating` (half stars × 2, 1 to 10), `text` (their words, or null), `rated_at`
(when they rated it, by their device's clock: the latest wins), `updated_at` and `updated_seq` (when the server took
it, and its change number for `GET /Reviews`), and `deleted`. What the item was is in `media`, written with the review,
so it outlives the item as history does. A review the person deletes keeps its row as a marker, its rating and words
cleared (§19, 24).

---

## 4. From playback to record

### What the listener hears

| Jellyfin event | What the recorder does |
|---|---|
| Playback started | Close any open session on the same Jellyfin session for a *different* item (`replaced` — Jellyfin sends no stop for it). Open a session per user on the play. Snapshot the item. Event `start`. |
| Playback progress **from the client** | Find the open session (open one if none — a client that never sent a start, or one that came back after an idle stop, §6.1). Add the interval since the last sample to the counters (§5.1). Note a pause, resume or seek as an event. Update `furthest_position`. Write the sample. |
| Playback progress **invented by the server** | **Ignored.** See below. |
| Playback stopped | Close the session with its last interval counted. Decide `end_reason` (§6.1) — and for an idle stop, use the last *real* position, not the one in the stop. Attach it to a viewing (§5.4). A stop with no open session is logged as `orphan-stop` and credits nothing (§6.3). |
| Session ended | Close anything still open on it at its last real report (`session-ended`). Jellyfin removes a session — the app's connection closing, a sign-out, a shutdown — **without** a stop for what it was playing. |
| User data saved | Log played-flag and resumable changes as events (§6.1 says why). A *mark played / unplayed* goes to §6.4. |
| Item removed from library | Set `media.removed_at`. For a series, season or album, everything in it too: Jellyfin removes the children with **one** event for the parent. Log it. Remove nothing. |
| User deleted | Set `users.deleted_at`. Log it. History is kept, unless the admin has turned on *Remove a person's history when their account is deleted*: then everything kept for the person goes (decision 35). |

### Jellyfin invents progress, and the plugin must not believe it

While something is playing and not paused, Jellyfin's server runs a one-second timer of its own that adds
exactly one second to the last position the client reported and announces it as a progress event — flagged
*automated*. It always adds one second a second, whatever the real speed, and it keeps going when the client
has vanished. Counting those would turn an app killed mid-episode into five to ten minutes of watching that
never happened, so **only reports from the client count**: for time, for position, and as proof the client is
still there.

### Which session a report belongs to

A report is matched to an open session by the client's **play session id** when it sends one, otherwise
by **Jellyfin session + item**. JellyMold sends no play session id today (§17 asks it to), so the second is
the rule that will carry most traffic at first; it is safe because one Jellyfin session — one app on one
device — plays one thing at a time.

### Open sessions are written down as they go

Each progress report updates the session's row, not only memory. A server that restarts mid-film therefore
loses at most one interval: on startup the sweeper closes every open session at its last sample with
`end_reason = restart`. The sweeper also runs every few minutes and closes anything with no real report for
15 minutes — longer than Jellyfin's idle timer (which fires 5 to 10 minutes after the last report), so it
only ever catches what Jellyfin did not.

---

## 5. Counting rules

Each rule below is a function of a session's samples, tested on its own with made-up sample streams (§15).

### 5.1 Actual seconds

Take consecutive reports *a* and *b* from the client. Δwall is the clock time between them, Δpos the change
in position. Jellyfin's reports carry **no playback speed** — there is no field for it anywhere in 10.10 —
so the rules are written not to need one.

| The interval | Actual seconds | Wall seconds | Also |
|---|---|---|---|
| *a* was paused | 0 | 0 | paused += Δwall |
| Normal play: 0 ≤ Δpos ≤ Δwall × 3.5 + 2 s | Δpos | Δwall | |
| Anything else — a seek either way, a skip button, a jump | min(Δwall, 15 s) | the same | seeks += 1 |

3.5 is a little above the fastest any client plays (JellyMold's ceiling is 3×), and is a setting.

What that means in practice:

- **Pauses count nothing**, and the time is kept separately.
- **A seek counts only the playing before it.** JellyMold reports a seek the moment it happens, so the
  interval before a seek is a few seconds long and the credit is a few seconds. A client that reports
  lazily is wrong by at most one report interval (10 s) per seek, which the 15 s cap bounds.
- **The cost of having no speed:** a short skip (ten seconds forward) inside an interval of ordinary play
  can pass as play, because 3.5× has to be allowed for. Worst case a few seconds per skip on a client that
  reports skips late; none on JellyMold, which reports them as they happen.
- **Rewinding and watching again counts again.** Two minutes watched twice is four minutes of your life.
  (How much of the *film* has been seen is a different number — `furthest_position` — and is what
  completion uses.)
- **Speed is honest both ways.** At 2× for ten minutes: actual 20 minutes of film, wall 10 minutes of
  evening. The app can show either.
- **Buffering** adds to neither: the position did not move.
- **An app that vanishes adds nothing.** Jellyfin's idle stop arrives minutes later at the same position:
  Δpos = 0, actual 0.

### 5.2 Completion

A viewing is **completed** when its furthest position reaches the server's own threshold — **decided
2026-10-30: follow Jellyfin's resume settings**, so the stats never disagree with Jellyfin's watched tick:

| Kind | Completed when | Jellyfin setting |
|---|---|---|
| Films, episodes, other video | 90% of the running time is reached | `MaxResumePct` (90 by default) |
| Audiobooks | fewer than 5 minutes remain | `MaxAudiobookResume` (5 by default). Jellyfin has its own rule for books because 90% of a twelve-hour book would leave seventy minutes unheard. |
| Music | **half the song, or four minutes, has actually been heard** — whichever comes first. Last.fm's rule, decided 2026-10-30. Measured in seconds heard, not position, so skipping to the middle does not count. | None used: Jellyfin's rule for anything under five minutes is "played once 5% is heard", which would count a song skipped after ten seconds as listened. |

`completed_at` is the moment it crossed, from the sample, not the moment the session ended.

**One server rule not followed:** Jellyfin also ticks any video shorter than five minutes
(`MinResumeDurationSeconds`) as soon as 5% of it has played. Following it would count a four-minute clip watched
after twelve seconds, so the plugin applies the percentage to everything and the two can disagree for very short
videos. Seen in the Docker test, whose generated films are four minutes long.

**An audiobook in several files.** One in a single file is one item. One split into a file per chapter is,
in Jellyfin, one item per file under the book; each file is recorded on its own, and the *book* counts as
finished when its last file is completed. The Docker test library will carry both shapes, because this is
the part most likely to differ from what is written here.

Position-based, like Jellyfin's own played flag: skipping to the end of a film completes it. Coverage
(how much of the timeline was actually seen) could be kept as well; it is not in v1, because it would be
the only number that disagrees with Jellyfin's tick and nothing in the app asks for it.

**The threshold applies going forward.** Each viewing records the threshold it was judged by; changing the
setting does not rewrite the past. A *recalculate* button on the admin page can re-judge everything if
that is ever wanted.

### 5.3 Credited time

Decided 2026-10-30:

- **Completed by reaching the threshold**: the full running time — the 90% rule.
- **Everything else is credited only the time actually watched**, never more than the running time: an
  unfinished viewing, and a viewing completed by a **tick** rather than by the position. So ticking
  something watched without playing it counts it as watched and credits **nothing**; and when JellyMold
  ticks an episode watched as its credits start at 85%, the viewing counts as watched and is credited the
  minutes actually played.
- **History imported at install sets the baseline.** The first import of Jellyfin's own watch state (§8.2)
  credits each watched item its running time, so the totals start from a real figure rather than zero.
  Other imports of past history without durations (Trakt, Letterboxd and the other files) are treated the
  same way, since they too describe watching from before the plugin existed. Sources with real durations
  (Playback Reporting, client sessions) follow the live rules.
- After that, **time only ever grows from actual watching.**
- **Music counts and credits on two different marks.** A song *counts as listened* at half or four minutes
  (§5.2), but its full running time is credited only once 90% of it has been heard; before that, the seconds
  actually heard. Half a song and a skip is the commonest thing in music, and crediting it in full would add
  time nobody listened to. Films, episodes and audiobooks have one mark for both.

Both numbers are always available: actual and credited, per viewing and in every total. The headline figure
in the app is credited time (decided 2026-10-30), with actual time beside it.

### 5.4 Viewings and rewatches

When a session ends it joins a viewing. Find this person's **latest viewing of the same media** (same
item, or a shared media key). The recorder decides when the session starts, and decides again when the session first
counts (§5.5), so a viewing that appeared in between is joined rather than doubled: above all the baseline, taken
half a minute after the server starts, by when an app may already have resumed (JRDisk, 2026-11-06).

| The latest viewing is… | This session… | Result |
|---|---|---|
| None | — | **New viewing** |
| Completed | starts at or past (threshold − 5 points) and within 6 hours of its last activity | **Joins it.** Watching the credits after a break, or a second session that ran on past 90%. |
| Completed | anything else | **New viewing** — a rewatch |
| In progress, last active more than 60 days ago | — | The old one becomes **abandoned**; **new viewing** |
| In progress | starts in the first 10% and at least 10 points before where it got to | The old one becomes **abandoned**; **new viewing** — started again from the top |
| In progress | anything else | **Joins it** |

So:

- **Episode 3 over two evenings is one viewing.** Wednesday resumes where Tuesday stopped.
- **Episode 3 again next month is a second viewing**, because the first completed.
- **Starting a film, giving up at 40%, and starting it again from the beginning a week later** is an
  abandoned viewing (its 40% of time still counts as time, but not as a watched film) and a new one.
- An abandoned viewing never counts as *watched*, so nothing is double-counted.

**Loops.** A player on *repeat one* does not always stop and start again; some just jump back to the
beginning. A report that jumps from past 90% to the first few seconds therefore closes the session there
and opens a new one, so each time round is a play of its own — a song on repeat counts every
time, and the jump is not mistaken for a seek.

Sixty days and the other numbers are settings with these defaults; each has a test.

### 5.5 Short plays

A session under the minimum (a setting per kind: 60 seconds of actual time for video and audiobooks, 30 for
music, where a skipped song is the norm) that does not complete anything:

- **joins** an in-progress viewing if it would (a minute of resuming something you are watching is real),
- otherwise is **kept as an uncounted session** — no viewing is created. The seconds are on record; they
  simply do not make "I watched it". Browsing a film's opening to see what it looks like is not a viewing.

A short play "completes" something only by **reaching** the completion point: one that *starts* past it (the end of a
finished film reported once more as the player closes) is not complete on its own account (decision 30).

### 5.6 Worked example

A 44-minute episode.

1. **Tuesday 21:00.** Plays from 0:00. Pauses at 20:00 for five minutes, resumes. At 25:00 the app is
   killed by an update. Jellyfin's idle timer stops the session about five minutes later at 25:00.
   *Session 1: actual 25:00, wall 25:00, paused 5:00, end `idle`. Viewing A opens, furthest 25:00 (57%),
   in progress, credited 25:00.*
2. **Wednesday 20:30.** Resumes at 24:30, plays to 41:00, stops. *Session 2: actual 16:30. Viewing A
   crosses 90% at 39:36 → completed at that moment. Actual 41:30 (thirty seconds watched twice), credited
   44:00.*
3. **Wednesday 20:50.** Reopens it at 41:00 to watch the end credits. *Session 3 starts past 85% within
   six hours of A's last activity → joins A. A's actual becomes 44:30; still one viewing.*
4. **A month later.** Starts it from 0:00. *A is completed and this starts at 0% → viewing B, a rewatch.
   Ordinal 2.*

---

## 6. The awkward cases

### 6.1 Abandoned sessions — the 2026-10-29 incident

An app update closed JellyMold mid-episode; Jellyfin ended the session five minutes later; a later session
ran it to 96%; earlier, the episode had briefly left Continue Watching for a reason nobody could
reconstruct.

**What Jellyfin's source says happens when an app vanishes mid-play.** Every five minutes Jellyfin looks for
plays with no report from the client for over five minutes, and stops them — 5 to 10 minutes after the last
report. It sends that stop **at the position its own one-second timer has reached** (§4), which by then is 5
to 10 minutes *past* where the viewer actually was. And it judges *watched* from that position like any
other stop. So:

- **Resume lands late.** The resume point Jellyfin keeps is the invented one, minutes ahead of where the
  viewer left.
- **A play abandoned near the end can be marked watched.** An episode left at 80% can be stopped at 95%,
  ticked played, its position reset — and **it leaves Continue Watching.** Starting it again clears the tick
  (Jellyfin does that on every start), and it comes back.

That is one plausible account of the 2026-10-29 episode that briefly vanished. It is not proven — nothing
recorded the session — but it is exactly the kind of thing this plugin makes provable next time, and it
suggests an idea (§16, idea 10) and a note for the app (§17).

**What the plugin records about each part:**

- **The vanished session** ends `idle`, at the **last real report's** position and time; the stop's own
  position is ignored. The test: a stop arriving more than five minutes after the client's last report.
  Jellyfin marks nothing to say the stop was its own, but it never carries a play session id — so once
  JellyMold sends one (§17), the test becomes exact for JellyMold.
- **A client that comes back.** If real reports for the same item resume on the same Jellyfin session
  within 30 minutes of an idle stop (a long network drop while a buffered stretch played on), the session
  is **reopened** rather than a new one begun, and the gap is counted by §5.1's ordinary rules: if the
  position moved on as fast as the clock, it was playing all along.
- **The later session** to 96% completes the viewing in the ordinary way.
- **Leaving Continue Watching** is a change in Jellyfin's own user data: the played flag went on, or the
  position went to zero. The recorder keeps the last known played flag and position per person and item,
  and logs a `played-flag-on/off` or `resumable-on/off` event *only when one changes*, with the device and
  the reason Jellyfin gave (playback finished, marked played, playback started…). Continue Watching is
  exactly *not played, position above zero*, so the question "when did this leave Continue Watching, and
  why?" becomes one query — and an idle stop that ticked something played will show as exactly that.

Logging changes rather than every save keeps it small: Jellyfin saves user data on every progress report.

### 6.2 Server restarts

Covered in §4: open sessions are on disk, closed at their last sample with `end_reason = restart` on the
next start.

### 6.3 Offline viewing

JellyMold plays downloads with no server and keeps where it got to (`WatchStateQueue`). Today, back online,
it replays a **stop** at the furthest position and then a **mark played** if finished. To the plugin that
looks like a stop with no play before it, then a tick — no time, and the tick would read as *marked without
playing*.

So the API takes **client sessions** (§9.3): the app posts what it watched offline — item, when, from and to
which position, actual seconds — *before* replaying the stop and the mark. Each is marked `client`.
Duplicates are refused: by the app's own id for the session (posting twice changes nothing), and by
overlap — a client session covering the same person, item and time as a live session is the same watching.

Then the replayed stop is an `orphan-stop` (logged, credits nothing) and the mark falls under §6.4's first
rule and confirms the client session's viewing.

### 6.4 Marked watched or unwatched

Jellyfin tells the plugin *why* user data was saved, and a tick from a person or an app (`TogglePlayed`) is
distinguishable from Jellyfin's own judgement at the end of a play (`PlaybackFinished`). Two things still
need care:

- **JellyMold marks things played itself**: when an episode finishes, `markPlayed` calls Jellyfin's *mark
  played* — the same call a person makes by ticking it, with the same reason.
- **Jellyfin clears the tick every time something starts playing.** That is a `played-flag-off` event with
  the reason *playback started*, and it is not an unmark.

So a tick is only a *manual* mark when nothing explains it:

| A *mark played* arrives… | Result |
|---|---|
| While a session of that item is open, or within 10 minutes of one ending or being received | It **confirms that playback**: the session's viewing is completed. If the position had not already reached the threshold, it is `completed_by = mark` and credited the time actually played (§5.3). No new viewing. |
| Within 10 minutes of a viewing of it completing | Nothing new — a duplicate. |
| Otherwise | A **marked viewing**: completed, so it counts as watched, with no actual time and **no credited time** (decided 2026-10-30). |

| A *mark unplayed* arrives… | Result |
|---|---|
| Within 24 hours of a marked viewing of that item | That viewing is **retracted** — kept, not counted. A slip of the thumb should not be on the record for good. |
| Otherwise | Logged as an event. History is not changed: having watched something stays true. |

Marking a whole series (or album) watched in Jellyfin marks each episode (or track), which arrives as one
mark each and becomes one marked viewing each.

### 6.5 Several people on one play

Jellyfin lets a session carry more than one user. Each gets their own session row and their own viewing.

### 6.6 What is not recorded

- **Recorded from v1 (decided 2026-10-30):** films, episodes, other videos (home videos), **music and
  audiobooks** — in exactly the same way, with only completion and the short-play minimum differing by kind
  (§5.2, §5.5). JellyMold does not play music or books, but a JellyMold Music or JellyMold Books may follow
  as separate apps, and any other app can read it meanwhile.
- **Never**: trailers, theme songs and theme videos, extras (featurettes, deleted scenes), Live TV, and
  e-books (reading is not playback).
- **Users switched off** on the settings page.

Short plays are recorded but uncounted (§5.5), so nothing is silently lost.

---

## 7. Surviving deletion

Every session and viewing points at a `media` row holding the item as it was. When Jellyfin removes the item,
the row gains `removed_at` and nothing else changes. The API returns removed items like any other, with
`InLibrary: false`, and the app can still merge them across servers by their provider ids.

If the same media comes back under a new item id — a better rip, a rebuilt library — its media keys match,
so the new item continues the old item's viewings (resumes the in-progress one, counts as a rewatch after a
completed one) instead of starting from nothing.

---

## 7a. A person's record from other servers

*Added 2026-11-30, asked for by the app's session; the maintainer's rule: "both statistics and reviews should be
user-specific, not server-specific… it's my data we're logging."*

Someone signed in to two servers watches and rates on both. Their app keeps their record on the server it prefers,
and sends it what they rate and watch on the others, so the record survives being signed out of another server, the
item being deleted there, and the same film turning up here later under an item id of its own. What the app does is in
`../JellyMold`; what the plugin keeps is this.

- **A title is matched, not trusted.** The app describes each one as the other server did (an `ItemRef`), and the plugin
  decides which item here it is: **this library's copy** where the person can see one with the same provider ids (a
  film or series by its own, an episode by its own or by its series' and its numbers, through Jellyfin's own query as
  that person); else **the title as already kept here** for this person (a copy since removed, something an import or an
  earlier call named; one provider id in common is enough); else **a new title kept from what the app said**
  (`media.origin` `elsewhere`, with an id made from its provider ids, as an unmatched import's is). A library item the
  person has never watched or rated is never taken for theirs unless Jellyfin finds it for them, so nobody learns of a
  library they cannot see. The other server's item id is never taken for one of this server's.
- **One review a person a title.** A review is found by the title's keys, whichever copy or server it was rated on: `GET`
  of this library's copy finds a review made of the same title elsewhere, and the next rating moves it onto this copy
  (its `item_id` changes; the feed tells the person's devices). Before, a better rip rated again made a second review.
  The app matches reviews by provider ids already.
- **Other servers' history is the person's history here**: each entry a viewing of its own, `source` `other-server`,
  of this library's copy where it has one, and counted like any other — in `/History`, `/Changes`, the summary, the
  stats page, year by year, and the export. Its played time is one session, as an imported Playback Reporting play is,
  so it counts towards streaks. Sending an entry again updates it (idempotent by the server's id and the entry's own);
  an entry its server stops counting is taken back here too, and kept.
- **Never counted twice.** A viewing this server already has of the same title, within 12 hours (24 against
  Jellyfin's estimated dates), is the one that counts; the other server's is kept beside it, superseded. This server's
  own record always wins over another's account, so a reinstalled server sent its own old history counts it once.
- **Ticks with no date** (a Jellyfin played flag with no last-played date, on a server without the plugin) count as
  watched and fall in no year or day. `started_at` cannot be null (§10.2 forbids changing it), so they are stored at the
  epoch, which no real viewing has, and the API gives `0001-01-01` with `Undated: true`. One counts only where the person
  has no viewing of that title here at all.
- **The seconds are the other server's.** It, or the app, judged completion by its own rules; they are not judged again.

---

## 8. Importing past history

**Everything before the cutover comes from imports; everything after it from live recording.** The cutover
is `users.recording_since`, set when recording starts for that person. Imported records dated after it are
skipped: live recording has them, better. (Plex's are kept: they are another server's plays, §8.7.) **The cutover cannot be moved by hand** (decided 2026-10-30): the
brief allowed moving it earlier, and nobody could name a case for it. An import that got something wrong is
undone on its own (§8.1).

### 8.1 Rules every import follows

- **Preview, then commit.** An import first reports what it would add — new viewings, ones that duplicate
  something already there, items it could not match — and writes nothing until committed. A preview nobody
  commits is not listed, and is cleared after a day: it is a note of what an import would add, not history
  (decided 2026-11-14).
- **Undo.** Undoing an import marks its viewings `undone`; any viewings it had superseded count again.
  Undoing an *import* is not deleting *history*: the rows stay, with the reason.
- **What was played since stays.** Where live play carried an imported viewing on (episode 3 half-watched at
  install, finished the next evening), undo keeps the played part as a viewing of its own and moves its sessions
  there; only what the import said stops counting. It counts as finished only if it finished while being played,
  so credits watched after a film the import said was watched stay the credits. Importing the same records again
  leaves that viewing to live recording rather than counting the import's part a second time (decided 2026-11-06).
- **Idempotent.** Every imported record carries its source's own key (a Playback Reporting row id, a Trakt
  history id, a user and item and date for Jellyfin's watch state). Importing twice adds nothing.
- **Matching** by provider ids to the library. **Unmatched items are kept** with whatever the source knew
  (title, year, ids) — the media may never have been on this server, and the app may hold it elsewhere.
- **Never double-count.** Two records of one viewing — from two sources, or an import and live — are the
  same viewing when they are the same person and media and their dates are within 12 hours (24 for
  Jellyfin's estimated dates). The better source wins and the other is kept as `superseded`:
  live › client › Playback Reporting › Trakt, Simkl, Plex › files › Jellyfin watch state.

### 8.2 Jellyfin's own watch state (no account needed)

For each person: every played item — film, episode, track, audiobook — becomes one completed viewing dated by
its last-played date, credited its running time, marked `estimated`. Every started item (a position, no tick)
becomes an in-progress viewing credited its position. Runs automatically for each recorded person when
recording starts. **This is the baseline** (decided 2026-10-30): the one place a tick earns its running time,
so the totals start from everything already watched; it is estimated, and it can be undone.

Three things Jellyfin's source says about these numbers, which keep the import honest:

- **"Last played" is the last time it was *started*** — including a resume — not when it was finished.
- **The play count goes up on every start**, resumes included, so it is not a count of viewings. It is kept
  as information only and never turned into rewatches.
- **Something part-way through a rewatch reads as unwatched**, because starting it cleared the tick. It
  imports as in progress, and the earlier, completed viewing is invisible to this source.

**Already-deleted items.** Jellyfin does not delete watch data with the item (nor with the user), and 10.10
lets a plugin read it by key with no item (`IUserDataRepository.GetAllUserData`). The keys are built from
provider ids: a film is stored under its bare TMDb id, its IMDb id and its old item id; an episode under its
series' first provider id followed by the season and episode as three digits each (`81189` `001` `005`).
So keys that match no current item can be turned back into provider ids — recovering watched films and
episodes the API hides. What cannot be recovered is a *title*: the keys hold ids, not names, and a bare
number does not say which provider it came from (a film's rows are written together, which is the way to
tell). Two ways to name them, both in Phase 2's estimate: ask Jellyfin's own metadata providers, or leave the
names to the app, which may hold the same media on another server. **10.10 only** — that interface is gone
in 10.11 (§14).

### 8.3 Playback Reporting's database

If `<Jellyfin data>/playback_reporting.db` is there, read it directly and read-only (not through that
plugin's admin API). Its one table, `PlaybackActivity`, holds a row per play: `DateCreated`, `UserId`,
`ItemId`, `ItemType`, `ItemName`, `PlaybackMethod`, `ClientName`, `DeviceName`, `PlayDuration` (seconds,
pauses already subtracted). Each row becomes a session, and the sessions are assembled into viewings with
§5.4's rules. What its schema forces on the import:

- **No positions**, so completion is judged as seconds played against the running time where the item
  still exists, and left in progress where it does not.
- **Dates are the server's local time, stored as text with no offset.** They are converted with the
  server's time zone; the hour repeated when the clocks go back is genuinely ambiguous, and those rows are
  flagged rather than guessed.
- **Only the first user of a play** was ever recorded, and **plays under about 20 seconds** never were.
- **No primary key**, so each row's import key is its date, user and item together — the same three
  columns that plugin uses to find its own rows.
- For deleted episodes, series, season and episode are parsed back out of `ItemName`
  (`"Series - s01e02 - Title"`).

Admin-only and server-wide: it holds everyone's rows.

### 8.4 Trakt and Simkl

Per person, sign in with a device code (the kind where a site shows a short code to type on the phone), then
page through the watch history: dates and provider ids, no durations — so `estimated`, credited at running
time. Our own API app with each service. **Held until their terms for a paid app are settled** — an email to
each first (decided 2026-10-30). Note that Trakt's free tier allows one connected app, and the official Trakt plugin is already
installed on JRDisk: a person using it would have to disconnect it or pay to use ours. Reading a Trakt
*export file* (§8.5) avoids both.

### 8.5 Files

- **Trakt export** (the JSON files from Trakt's export page) — dates and provider ids.
- **Letterboxd's export** — the zip, or one of its files (decision 31): history from `diary.csv` (watched dates and
  a rewatch flag) and from `watched.csv` for films the diary never logged; each film's rating and newest review, from
  `ratings.csv` and `reviews.csv`, as the person's own review of it. **No provider ids**: matched by title and year,
  then by the TMDb id the server's own TMDb provider gives for that title and year, so fewer land unmatched, and the
  preview says which.
- **A documented CSV** for anything else: date, type, title, year, provider ids, series, season, episode,
  seconds.

### 8.6 Where a person does an import for themselves

**Jellyfin's dashboard is for admins only** — a non-admin cannot open a plugin's page. So everything a
person does for themselves (connect Trakt, upload a Letterboxd file, look at an import's preview) is done
from JellyMold through the API, and the admin page can do the same on anyone's behalf. Server-wide imports
(Jellyfin's watch state, Playback Reporting) are admin actions.

### 8.7 Plex: a household moving over

*Added 2026-12-19 (decision 36).* An admin brings in everyone's watch history from a Plex Media Server they own, on the
settings page, in four steps: sign in with Plex, choose the server, check which Plex account goes to whom here, then
look over the preview and import. Nobody else does anything.

- **Signing in is Plex's own.** The plugin asks Plex for a sign-in code (`POST plex.tv/api/v2/pins`), the page opens
  Plex's sign-in page with it in a new tab (`app.plex.tv/auth`), and the plugin asks Plex every few seconds whether the
  code has been used. No Plex password passes through the plugin. The token Plex gives is held in memory only: never
  written to the database, the settings or a log, never returned by the API. It is forgotten, and ended at Plex
  (`DELETE plex.tv/api/v2/users/signout`), when the admin signs out of Plex on the page, an hour after it was last
  used, or when Jellyfin stops. Until then Plex lists it among the account's authorised devices as *JellyMold
  Companion*, under an id the plugin makes once and keeps in its settings.
- **Servers the account owns.** `plex.tv/api/v2/resources`, those that provide a server and are owned: only an
  owner's sign-in reads everyone's plays (Plex's API reference, *List Playback History*: "Admin can see all users,
  others can only see their own"). The server's addresses are tried, local ones first, and the first that answers is
  used. A server none of whose addresses answers from here says so, with the addresses tried.
- **Plex's accounts** come from the server's `/accounts`, each with its number of plays. Each is paired with the person
  here of the same name, ignoring case, spaces and punctuation; the admin can change a pairing, or leave an account
  out. An account with no one here is not imported. Plex's managed profiles (a child's, say) are accounts like any other
  on the server, so they come too.
- **The plays**: `/status/sessions/history/all`, a page at a time. Each is one finished viewing, dated when Plex counted
  it watched, credited its running time and marked `estimated`, as a Trakt export's are (§8.5): Plex keeps no seconds
  and no unfinished plays. Its source key is the server's id and the play's own (`historyKey`), so importing again adds
  nothing.
- **Matching.** A title still on the Plex server is matched by its IMDb, TMDb and TVDB ids (Plex's `Guid` entries, or
  an older agent's `guid`), and an episode by its show's ids and its numbers, all fetched from the server in batches.
  A title deleted from Plex since has only its name, year and numbers: a film is matched by title and year, as
  Letterboxd's are, and an episode by its show's name and its numbers, where only one show here has that name. Films and TV only for now; music, photos and other
  videos are counted in the preview's notes and left out.
- **Plays after the cutover are kept**, unlike every other import's. Plex's plays are another server's, which live
  recording here never saw, so a household that uses both for a while keeps both. The duplicate rule (§8.1) still
  applies: the same film on Plex and here within 12 hours is one viewing, and this server's live record wins.
- **Precedence**: with Trakt's API (3): real dates, no seconds.
- **One import for everyone**, like Playback Reporting's: undone as a whole, and a deleted account's part goes with
  them when that is turned on (decision 35).
- **Plex's terms of service** call software that talks to a Plex server *Interfacing Software*. It is allowed; its
  maker is asked to give a privacy notice in line with Plex's privacy policy, and a copyright notice in its source.

---

## 9. The API

Base path `/JellyMold/v1`. JSON in Jellyfin's own style (PascalCase, which the app's decoders already
expect). Times in seconds, dates ISO 8601 in UTC. The full contract is published as an OpenAPI document in
the repository during Phase 1 — it is what the app integration is built from.

### 9.1 Access

- **Every endpoint needs a signed-in user**, using Jellyfin's ordinary policy (a bare `[Authorize]`), never
  the admin one.
- **The user is the token's**, read from the caller's own sign-in (the `Jellyfin-UserId` claim) — never from
  a path or a body. An optional `UserId` is honoured only for admins; anyone else passing another person's id
  gets 403. (The official Trakt plugin trusts a user id in the path without checking it against the caller;
  this is the mistake to avoid.)
- **An API key** signs in as an admin with no user, so it must always name a `UserId`.
- Admin-only endpoints are marked so. **No GET changes anything.** Every input is bounded (pages of at most
  500, uploads of at most 20 MB, dates within sane ranges), and every query is parameterised SQL —
  nothing from a request is ever pasted into a query.

### 9.2 Endpoints

| | |
|---|---|
| `GET /Info` | **Discovery.** Plugin and API version, feature list, the counting rules in force (threshold, minimum play), and for the caller: recorded or not, recording since, admin or not. 404 means no plugin; that is how the app tells. |
| `GET /Summary?Tz=Europe/London` | **The stats page in one request.** See below. |
| `GET /Films?Order=recent\|title&StartIndex&Limit` | Every film watched or under way — the *More* page. |
| `GET /Series?Order=recent\|mostWatched\|mostComplete\|title&…` | Every series, with episodes watched, episodes in the library now, time, last watched. |
| `GET /Series/{seriesId}` | One series: each episode's viewings, first watched, rewatches, time. Also by provider id for a removed series. |
| `GET /Items/{itemId}/History` | One item's viewings or listens, with their sessions. Works for removed items. |
| `GET /History?From&To&Kind&StartIndex&Limit` | The history, newest first. `Kind` narrows it to films, episodes, music or audiobooks. |
| `GET /Changes?Since={token}&Limit` | **The change feed** (§9.4). |
| `GET /Sessions?ItemId&From&To` · `GET /Sessions/{id}` | Sessions and their events: the diagnostics (§16, idea 7). |
| `POST /ClientSessions` | **Watching done offline** (§9.3). |
| `GET /Reports/Years/{year}?Tz` | Year in review. |
| `GET /Export?Format=json\|csv` | The caller's whole history, and their reviews. Admins may pass `UserId` or `All`. |
| `GET`, `PUT`, `DELETE /Items/{itemId}/Review` · `GET /Reviews?Since` | A person's own ratings and short reviews (§16 idea 17), and a change feed of them. |
| `POST /Reviews` · `POST /History/OtherServers` | Ratings of titles from anywhere, and a person's history from other servers (§7a). |
| `GET /Titles/Search?Term&Types&Limit` · `GET /Titles/Series/{tmdbId}/Seasons` | Films and shows outside the library, and a show's seasons, from TMDB through the server's own TMDb provider, for rating something watched elsewhere (§19, decision 29). |
| `GET /Imports` · `POST /Imports/{source}/Preview` · `POST /Imports/{id}/Commit` · `POST /Imports/{id}/Undo` | §8. |
| `GET /RemoteAccess` | How the server is reached from outside its LAN: remote connections on or off, who counts as on the LAN, the published addresses, the server's networks, its Tailscale address, and whether it runs in a container (§19, decision 33). |
| `GET /Admin/Status` · `POST /Admin/Backups` · `POST /Admin/Restore` | Admin: database size and health, back up now, restore. |

### `GET /Summary`

Built for what `StatsView` shows today, plus what the record makes possible:

```json
{
  "AsOf": "<change token>",
  "Films":    { "Watched": 212, "UnderWay": 3, "ActualSeconds": 1520000, "CreditedSeconds": 1610000,
                "AverageRuntimeSeconds": 7020, "Longest": { "Item": { … }, "RuntimeSeconds": 13200 },
                "Recent": [ /* five FilmRows */ ] },
  "Episodes": { "Watched": 3412, "ActualSeconds": …, "CreditedSeconds": …, "AverageRuntimeSeconds": 2580 },
  "Series":   { "Started": 88, "Finished": 21, "MostWatched": { "Series": { … }, "CreditedSeconds": 1483000 },
                "Recent": [ /* five SeriesRows */ ] },
  "Total":    { "ActualSeconds": …, "CreditedSeconds": …, "WallSeconds": … },
  "Streaks":  { "CurrentDays": 4, "LongestDays": 37, "LongestFrom": "2026-03-02", "LongestTo": "2026-04-07" },
  "TopFilms": [ … ], "TopSeries": [ … ],
  "Recent":   [ /* last ten viewings */ ],
  "ByYear":   [ { "Year": 2026, "Viewings": 812, "ActualSeconds": …, "CreditedSeconds": … } ],
  "Music":      { "Listens": 9120, "ActualSeconds": …, "TopArtists": [ … ], "TopAlbums": [ … ], "TopTracks": [ … ] },
  "AudioBooks": { "Finished": 14, "UnderWay": 2, "ActualSeconds": … }
}
```

The video sections are shaped for JellyMold's stats page. `Music` and `AudioBooks` are deliberately small in
v1 — enough for any app to show something — and grow when an app that plays them wants more.

Days are the caller's: the app passes its time zone, and a day runs from 04:00 to 04:00 so a 1 a.m. episode
belongs to the evening it started in. A streak is consecutive days with something counted.

Every item in every response carries what the app needs to merge copies across servers: provider ids,
series provider ids, series name, season and episode numbers, and `InLibrary`.

### 9.3 `POST /ClientSessions`

```json
{ "Sessions": [ {
    "ClientSessionId": "3F2C…",          // the app's own id: posting twice is harmless
    "ItemId": "…",
    "StartedAt": "2026-10-28T19:02:11Z", "EndedAt": "2026-10-28T19:47:40Z",
    "StartPositionSeconds": 0, "EndPositionSeconds": 2600, "FurthestPositionSeconds": 2600,
    "ActualSeconds": 2600, "WallSeconds": 2600, "PausedSeconds": 120,
    "PlaybackRate": 1.0, "DeviceName": "Jon's iPhone", "Offline": true } ] }
```

The answer says, per session, `Accepted`, `Duplicate` or `Rejected` with a reason. Bounds: at most 200 a
request; not in the future; no older than a year; ended after it started and within a day of it; actual
seconds no more than the elapsed time allows; positions within the running time. The item must exist, or
have a snapshot from before it was removed.

### 9.4 The change feed

Every write to a viewing or session takes the next number from a counter. `GET /Changes?Since=` returns
everything changed after that number — new and updated viewings, and the ids of any removed by an undone
import — plus a token for next time. The token also carries the database's identity, so if the database is
ever restored from a backup (and its counter goes backwards), the app is told to fetch everything once
rather than silently missing changes. The app's cached copy (on the device, and in iCloud when that returns)
then updates by deltas.

---

## 10. The database

### 10.1 Where and how

- One file, `<Jellyfin data>/jellymold/history.db`, with backups beside it in `backups/`. Under Jellyfin's
  data path, so a backup of Jellyfin's data folder includes it — and **not** in the plugin's own folder,
  which carries the plugin's version in its name and is replaced on every update. (Intro Skipper, Streamyfin
  and Playback Reporting all keep their databases in the data path for this reason.)
- **The SQLite library Jellyfin already loads** — `Microsoft.Data.Sqlite` 8.0.11, which 10.10.7 pins —
  referenced but not shipped in the release zip. Two native SQLite builds in one process is a known way for
  plugins to crash a server; Intro Skipper and Streamyfin ship only their own dll for the same reason.
- Plain SQL through a thin data layer — no Entity Framework. The schema is small, and the whole point is
  migrations we write by hand and can see are harmless (§10.2); generated migrations on SQLite rebuild
  tables to change a column, which is the destructive pattern this design exists to avoid.
- WAL mode, so the API reads while the recorder writes. One writer (§2).

### 10.2 Migrations only ever add

- The schema version is stored in the file. Each migration is a numbered SQL script, run in a transaction.
- **Additive only**: new tables, new columns, new indexes. A test reads every migration script and fails
  the build on `DROP TABLE`, `DROP COLUMN` or a table rename. A real reshape is done by creating a new table,
  copying, and leaving the old one in place.
- **A backup before every migration**, kept indefinitely: `history-before-v3.db`.
- **A newer database than the plugin understands** (someone downgraded) is opened read-only: nothing is
  recorded and the dashboard says why. It is never "repaired".
- **The upgrade path from every released schema is tested**: each release adds a fixture database of its
  schema with sample data to the tests, and every later version must migrate it with nothing lost.

### 10.3 Backups

Nightly, as a Jellyfin scheduled task: a consistent copy (SQLite's own `VACUUM INTO`, safe while it is in
use) to `backups/history-2026-10-30.db`. Keeps seven daily and four weekly. *Back up now* and *restore* on
the admin page; export as a third copy anywhere.

### 10.4 Startup check

An integrity check on every start. If it fails, the damaged file is kept aside for salvage, the latest good
backup is restored automatically (losing at most a day), recording continues, and the dashboard shows a
warning naming what happened. Never a silent fresh start.

### 10.5 How big

A heavy household — six people, three hours of video each a day:

| | Rows a year | Size a year |
|---|---|---|
| Sessions | ~11,000 | ~4 MB |
| Viewings | ~8,000 | ~2 MB |
| Events | ~90,000 | ~7 MB |
| Media snapshots | ~5,000 new | ~3 MB |
| **Video history, with indexes** | | **~25 MB** |
| Music — three of them, two hours a day | ~80,000 track plays | **~30 MB** more |
| Progress samples, if kept forever | ~3.5 million | ~220 MB |
| Progress samples, 30 days (default) | ~300,000 standing | ~20 MB, flat |

Music is the biggest contributor by count, because a track is three minutes where an episode is forty. A
typical household (two people, two hours of video and an hour of music a day) is about ten megabytes a year;
twenty years of the heavy household is about a gigabyte. Keeping history forever costs nothing worth
discussing; keeping every progress sample forever is the only choice that does, and it is a setting.

---

## 11. The admin settings page

In Jellyfin's dashboard, under the plugin. Under its title, first of all, a short note that the plugin is made for
JellyMold, with a link to the app on the App Store (`https://apps.apple.com/app/id6813179451`, added 2026-11-14;
moved under the title 2026-11-16).

The plugin has a second dashboard page, **JellyMold Stats** (added 2026-11-16): an item of its own in the dashboard's
menu, under *Plugins* beside Playback Reporting's, showing the stats page (§16 idea 12) inside the dashboard. The page
uses the dashboard's sign-in, so an admin sees it at once with the choice of whose stats; it takes the dashboard's
theme rather than the computer's, is sized to its content so the dashboard does the scrolling, and opens Jellyfin's
own pages in the dashboard rather than inside itself. Jellyfin 10.10 gives every plugin's item a folder icon; 12 shows
the one asked for (`bar_chart`).

The settings page is in that menu too, as **JellyMold Companion** (`settings` icon), above JellyMold Stats (added
2026-12-01). It has to be: the plugin's *Settings* button opens the first of a plugin's pages on Jellyfin 10.10, but on
12 the first one that is in the menu, so with only the stats page there, *Settings* opened the stats page on Jellyfin 12.

- **Stats on the web** (added 2026-11-14, §16 idea 12) — the stats page's address, to share with the household, and a
  button that takes the page's link out of everyone's Jellyfin menu, or puts it back.

  **JellyMold Stats is in everyone's Jellyfin menu** (added 2026-11-16), for people who are not admins and so never see
  the dashboard's item. **On by default** (decided 2026-11-16: it is how most people will find their stats). This is
  the second thing the plugin changes in Jellyfin itself (the first is idea 10), and the only one everyone sees. A link
  under Jellyfin's sign-in form, in its login disclaimer, came first (2026-11-14) and was **dropped before release**
  (2026-11-16): the menu reaches the same people every time they open Jellyfin, not only when they are signed out. Jellyfin gives plugins no place in an ordinary person's menu, but its
  web client reads extra side-menu links from its `config.json`, fresh each time it loads, and opens each in a new tab
  (10.10's classic menu and 12's both do). The plugin adds the link to that file **as Jellyfin sends it**, never to the
  file itself (`StatsMenuLink`, in front of Jellyfin's own handling of requests; `WebMenuLink` in the core): no
  permission to Jellyfin's folders is needed, and Jellyfin's updates, which replace the file, cannot undo it. Links an
  admin put there by hand are kept, and one already pointing at the stats page is not doubled. Jellyfin sends the file
  with no word on keeping it, so browsers keep it for weeks (a tenth of its age); the plugin has them ask again each
  time, link or not, so turning it on or off shows the next time Jellyfin is opened. A browser that kept the file
  before the plugin was updated needs one hard reload. Only Jellyfin in a browser, and the apps built on its web
  client, have this menu.
- **People** — who is recorded (everyone by default), each with *recording since* and their history's size.
- **Counting** — completion follows the server's resume settings (shown, with a link to where they are
  changed); the minimum play per kind; rewatch and abandon windows; which kinds are recorded (all on by
  default: films, episodes, home videos, music, audiobooks). **Music and audiobook settings are not shown** until
  an app plays them (decided 2026-11-14): they would change nothing anyone can see yet. Both are still recorded,
  with the settings they had.
- **Imports** — run Jellyfin watch state and Playback Reporting; see every import with its preview, commit
  and undo; per-person file imports on someone's behalf.
- **Export** — one person or everyone, JSON or CSV.
- **Backups** — the list, back up now, restore, keep how many.
- **Diagnostics** — database health, size, schema version, the last few errors, progress-sample retention.
- **Deleted accounts** — their history is kept, unless *Remove a person's history when their account is deleted* is on
  (under Keeping, off by default; decision 35).

---

## 12. Security and privacy

- **Within a household, people see only their own history**; admins see everyone's. The README says so
  plainly, because a person's viewing history is among the more revealing things they own.
- **Admin endpoints use Jellyfin's admin policy**; everything else the ordinary one (§9.1).
- **The stats page on the web** (`/JellyMold/Stats`, §16 idea 12) is open to anyone, as Jellyfin's own web client is,
  and holds no data: everything on it comes from the API by the viewer's own sign-in, so the rules above hold there
  too. In a browser where Jellyfin's web client is signed in to this server, the page uses that sign-in, matched by
  the server's id so a sign-in to another server is never sent here, and sends the token alone (naming itself would
  rename that device on the server). Otherwise it has its own sign-in form, which sends the password only to this
  server and shows in Jellyfin's devices as *JellyMold Companion*; signing out there ends that sign-in on the server.
  Its security policy lets it load and ask nothing from anywhere but its own server.
- **Trakt and Simkl tokens**, when they exist, live in the plugin's database, are never returned by any
  endpoint and never exported.
- **Reviews** (§16 idea 17) are the person's own, like their history: nobody else in the household sees them, and admins
  can read them. Deleting one clears its words rather than hiding them.
- **A person's record from other servers** (§7a) is kept like the rest of their history: theirs, readable by this
  server's admins. Which server keeps it is the person's choice, in the app; the app should say that its admins can read
  it. Only the person sends their own, and only where this server records them.
- **Whether a person is linked to Jellyfin's Trakt plugin** is read from that plugin's settings, in memory, only to
  answer yes or no to that person (§19, 24). Its tokens are tested for being there, and never kept, copied, logged or
  returned.
- **How the server is reached from outside** (`GET /RemoteAccess`, §19 decision 33) is told to anyone signed in: the
  server's networks and addresses, and whether remote connections and an address filter are on, but never the filter's
  addresses. A person setting up their own phone needs it, and Jellyfin already gives its LAN address to anyone who asks.
  Tailscale's status is read for it (decision 34), by Tailscale's local socket and only to read: of it, only the
  server's own Tailscale address, its name and whether it has an interface are kept, and the status is never logged.
- **Nothing leaves the server** except what a person deliberately connects (Trakt, Simkl) and what they
  export.
- Jellyfin's API conventions are followed for errors (401, 403, 404, 400 with a reason) so the app's error
  handling needs nothing new.

---

## 13. Licence

**Jellyfin is GPL, and so is this plugin.** It loads into the server's process and is built against the
server's own libraries, which makes it a derivative work. The libraries a plugin compiles against —
the `Jellyfin.Controller` and `Jellyfin.Model` packages — are published as **GPL-3.0-only** (the server
repository's own licence file is GPL-2.0), and the official template and plugins are GPL-3.0. So: **GPL-3.0**,
open source, in its own repository under `darkejon`. (Checked from the packages' declared licences, not legal
advice.)

**The app is unaffected.** JellyMold talks to the plugin over HTTP, exactly as it already talks to the GPL
Jellyfin server itself. Separate programs exchanging data over a network protocol are separate works — the
Free Software Foundation's own FAQ names sockets and pipes as how *separate* programs communicate — and the
GPL reaches the plugin's code, not the programs that send it requests. Three habits keep that clean:

- No code moves between the two repositories in either direction.
- **The API contract is published under a permissive licence** (CC0 or MIT), separately from the code, so
  the app's client is written from a document nobody can argue is GPL.
- The app never ships the plugin; the server admin installs it from the plugin repository.

---

## 13a. Building and distributing it

**Two builds from one codebase, each pinned exactly** (decided 2026-10-30):

| Build | For | Built against | Tested on |
|---|---|---|---|
| **10.10** | Servers still on 10.10 (JRDisk was one, until it moved to 12 by 2026-11-30) | .NET 8, `Jellyfin.Controller`/`Model` **10.10.7**, `targetAbi` 10.10.7.0 | A Docker copy of 10.10.7 |
| **12** | Current Jellyfin, JRDisk included | .NET 10, `Jellyfin.Controller`/`Model` **12.1.0**, `targetAbi` 12.1.0.0 | The local test server on the Mac (12.1.0) — never JRDisk without asking |

One project file builds both (one target framework each), and the few places the two Jellyfins differ sit
in the adapter (§2) behind a build switch. Neither build ships Jellyfin's own libraries.

**Each build's version starts with its Jellyfin major version** — `10.0.1.0` and `12.0.1.0` for release 0.1.0.
Jellyfin installs the highest version whose `targetAbi` it meets, with no upper bound, so without this a Jellyfin
12 server would be offered the 10.10 build whenever its number happened to be higher.

**Why pinned.** The Jellyfin plugin world has moved on: the official template now targets 10.11, its build
workflows default to .NET 10, and the `Jellyfin.Controller` package runs to 12.4. No template version ever
targeted 10.10. A plugin that asks for "the latest" gets the newest, and on an older server Jellyfin marks it
*Not supported* and never loads it. So the project starts from the template's late-2024 layout and pins every
Jellyfin package — as Playback Reporting v16 and Intro Skipper's 10.10 build do. The 12 build is pinned to
12.1.0, the oldest 12 release the local server runs, so it loads on 12.1 and later.

**The plugin repository is ours to host.** Jellyfin's release tooling (`jprm`) builds the zip; a GitHub
release carries it; but the shared workflow only writes a manifest for repositories under `jellyfin/`. So the
repository holds its own `manifest.json`, served from GitHub, which an admin adds under *Dashboard → Plugins →
Repositories*. Each version entry carries its zip's address, an **MD5** checksum (what Jellyfin checks before
installing), a changelog and its `targetAbi`. The manifest lists the 10.10 build and the 12 build side by
side; each server installs the newest version its ABI allows. Intro Skipper's manifest is the model.

**Downloads are counted, and nothing more** (§19, 23). Each version's zip address in the manifest is a small
Cloudflare Worker (`services/downloads`), which writes one data point to Workers Analytics Engine and sends the
download on to the same zip on GitHub. A data point holds the release, the build, the Jellyfin version the server
names in its request (`Jellyfin-Server/10.10.7`, else *browser* or *other*), and whether it was ours: our own check after
publishing, or (since 14 December 2026) a download by one of our own servers, told by comparing the request's address
with ours (`services/downloads/src/ours.js`), so the counts can leave them out. No address, country, server id or user
agent: the address is compared and dropped. The Worker keeps no logs; Analytics Engine keeps a data point
for three months, and GitHub's own counts, which go on rising, are kept for good. Nothing new leaves anyone's server:
it is the download a server makes anyway, to install or update. A server reads the manifest again before each download,
so the Worker's address can change from one release to the next. But while the manifest points at it, every install
and update depends on it, so packaging refuses to write a manifest pointing at a Worker that does not answer.

**An update waits for a restart.** Jellyfin's *Update Plugins* task (at startup, then every 24 hours) installs a
new version into a folder of its own and marks it *Restart*; the old one goes on running, marked *Superceded*, until
the server restarts. Jellyfin never restarts by itself, and nothing tells an admin who does not open *My Plugins*,
so a server that is never restarted runs the version it started with for months. Jellyfin's own restart (the
dashboard's button, `ISystemManager.Restart`, inside the same process) does load the new version: 0.6.0 to 0.7.0 in
five seconds on the Docker 10.10.7 server, and test builds 0.7.1 to 0.7.2 on the local 12.1 server, by the plugin's
own restart (tested 2026-11-19). But on 10.10.7 with **Playback
Reporting 16** installed, that restart fails ("attempt to write a readonly database", in Jellyfin's own library
database as it starts again) and the server stays down until its process is started again. Without Playback
Reporting it comes back, with this plugin or without it; with Playback Reporting it fails, with this plugin or
without it. Forum reports tie the same error to Playback Reporting. So the plugin restarts Jellyfin for its own
update at a quiet hour, except where Playback Reporting is installed, and says when a version is waiting (§19, 19).

**Settings a client needs are served by our own endpoints.** Jellyfin's plugin-configuration API is admin
only, so `/Info` is how a non-admin app learns the rules in force (Streamyfin does the same).

---

## 14. Jellyfin 10.10 and 12

10.11 rebuilt Jellyfin's database and broke plugins, and 12 followed. What that touches here:

- **Our database is ours** — a separate file, untouched by Jellyfin's own migrations, and the same file
  format under either build. A server upgraded from 10.10 to 12 keeps its history.
- **The Jellyfin adapter (§2) is where the builds differ.** Read from 12.1's source on 2026-10-30 (tag
  `v12.1`); what changed, and what the plugin does about it:

  | In Jellyfin 12.1 | Effect here |
  |---|---|
  | **The idle stop uses the last position the client reported**, not the invented one | The resume-lands-late fault of §6.1 is fixed upstream on 12; §16 idea 10 matters for 10.10 only. The plugin's own rule (end at the last real report) is right on both. |
  | Starting playback **no longer clears** the played tick | A rewatch stays ticked throughout. Nothing here depended on the clearing. |
  | **Alternate versions:** finishing one version ticks the film's other versions, with the reason a person's tick carries (`TogglePlayed`) | A tick is matched to a play of the same *media* (shared provider ids), not only the same item, so the other versions do not become extra viewings. Tested. |
  | `ItemRemoved` fires for every descendant, then the parent | Harmless: marking removed is idempotent. |
  | `User`, `PermissionKind` moved namespace; `IUserManager.Users` became `GetUsers()` | Behind `JELLYFIN_12` in the adapter. |
  | `IUserDataRepository` is gone; watch data is stored per item | The deleted-items recovery (§8.2) is 10.10 only. |
  | A server installs the highest plugin version whose `targetAbi` it meets, with no upper bound | Versions carry the Jellyfin major first (`10.x` / `12.x`, §13a). |
  | Ships `Microsoft.Data.Sqlite` 10.0.11 | The 12 build compiles against it. |
  | **A token in an address** is read only as `ApiKey`, unless an admin switches on legacy authorization (`EnableLegacyAuthorization`, off by default). 10.10 reads `ApiKey` and `api_key`, and writes `api_key` into its own addresses | The plugin's HLS subtitle addresses carry `ApiKey`, which both read (§16 idea 14). |
  | **HLS fMP4 video keeps the film's time** (`movflags=+frag_discont` on every video job). 10.10's clock starts at zero wherever a job begins — a resume, a jump — and only the init piece's edit list says where that was. MPEG-TS keeps the film's time on both | On 10.10, the plugin's fMP4 subtitle pieces say where the job began (§19 #20); on 12 they need nothing. |

  Unchanged: the one-second invented progress, the session ending with no stop, the resume settings and save
  reasons, the event-consumer pattern, the claims and policies.
- **Jellyfin restarts in-process**, and a build copied over the old one, in the same folder, is not reloaded by it:
  a new dev build needs the server process itself restarted (`tools/load-local.sh` quits and reopens Jellyfin.app;
  the Docker server restarts its container). An update from the catalog, in a folder of its own, is loaded by it
  (§13a).
- **The deleted-items recovery (§8.2) uses an interface 10.11 removed.** On 12 it would have to read
  Jellyfin's new database directly, or not exist. It matters most for servers that have been running for
  years, so the 10.10 build gets it first.

---

## 15. Test plan

**Unit tests (xUnit), the bulk of it.** The counting rules are plain functions of sample streams, so each
case is a few lines of made-up samples and an expected result:

- Normal play; pause and resume; a long pause; seeks forward and back; skip buttons; 2× and 0.5×; buffering.
- An app that vanishes, then Jellyfin's idle stop at its invented position — with the server's one-second
  ticks arriving all the while, and ignored. The client coming back within 30 minutes. A session that ends
  with no stop. A server restart mid-play. A stop with no start. A new item started with no stop for the old.
- A series removed from the library: every episode's snapshot marked, from one event.
- Music and audiobooks: a song on repeat-one that jumps back rather than restarting; a skipped song under the
  minimum; an album ticked played; an audiobook finished with four minutes left; a book in one file and a
  book in a file per chapter.
- Credited time: a tick without playing (counts, credits nothing); JellyMold's tick at 85% (credits what was
  played); the install-time baseline (credits running time).
- Completion crossing mid-interval; a second session past 90% joining; the credits watched after a break.
- Resuming the next day; restarting from the top; abandonment after 60 days; a rewatch a month on.
- Short plays that join and short plays that don't.
- Marks: the app's own mark after playback; a manual mark; a duplicate mark; an unmark within 24 hours and
  after. Marking a whole series.
- Two users on one session. A client session; the same posted twice; one overlapping a live session.
- The same media under a new item id.

**Migrations.** A fixture database for every released schema version, migrated to the newest, compared row
for row. The script check that fails on anything destructive.

**Imports.** Fixtures for each source — a Playback Reporting database built from its real schema, a fake
library for Jellyfin's watch state, a Letterboxd CSV, a Trakt export. Each checked for: what the preview
says, idempotency (twice adds nothing), undo, and the precedence between sources.

**The API, end to end, on both builds.** A script signs in as an admin and as an ordinary user, plays items by
sending the same playback reports a real client sends, and checks the plugin's answers — including that the
ordinary user can read their own history, cannot read the admin's, and cannot call admin endpoints. It runs
against the local 12.1 server and against the Docker 10.10.7 server, and both must pass before a release.

**Manual.** Each phase ends with a short list for the maintainer to run with the web client and the app
(§18), on the local server.

---

## 16. Beyond watch history

Each with an effort guess: **S** a day or two, **M** most of a week, **L** one to two weeks.

**Chosen 2026-10-30: 1, 2, 3, 4, 5, 8 and 10 — every idea the plugin can deliver.** 6 needs no plugin (it is
app work); 7 arrives with Phase 1 anyway. 9 was left out of the list the maintainer chose from, by mistake, and
is still to be asked.

| # | Idea | What it takes | Effort |
|---|---|---|---|
| 1 | **A per-person store for JellyMold's own data** — settings, quiz records, learned intros — so devices sync without iCloud (off while the app is on a free developer account), and households and future non-Apple apps get it too. | A versioned document per person per key, written with *only if it is still the version I read*. On a clash the server refuses and the app merges with the rules it already has (`PerItemStore.merging`, the quiz logs' unions) and tries again. **The merge rules stay in the app, in one place**; the server stores and arbitrates. | **M** |
| 2 | **Quiz rounds for devices without Apple Intelligence** — rounds built on a capable device stored on the server, so the 14 Pro can play them. Scores shared across devices. A household leaderboard per programme. | Rounds are documents in idea 1's store, keyed by item: **S** on top of 1. The leaderboard is the first thing that shows one person's data to another, so it needs an opt-in per person: **M**. | **S** / **M** |
| 3 | **Subtitles ready before they are needed** — extract text subtitle tracks at scan time so the first request is instant. | Jellyfin already does the right thing *late*: the first request for any embedded subtitle of a file extracts **all** of that file's subtitle tracks in one pass and keeps them for good (in its data folder, never cleaned). Nothing does it at scan time. So this is a scheduled task that triggers Jellyfin's own extraction for new items — no second copy. One cost to weigh: Jellyfin's pass takes picture-based (PGS) tracks too, which can be tens of megabytes each. | **S** |
| 4 | **Intro and credits segments for every app** — publish skip segments from clearly named chapters and from intros JellyMold learns across a season. | 10.10 lets a plugin provide media segments. **Named chapters are already covered** by the *Chapter Segments Provider* on JRDisk (admin-editable patterns for intro, recap, preview, credits and commercials — though its default *commercial* pattern matches any chapter title containing "ad", like "Shadows", which is worth a look on JRDisk). The new part is the app's **learned** intros, posted to the plugin and published as segments, so the web client and TV apps get the Skip button too. Two limits in Jellyfin: providers are asked only by a scheduled task (every 12 hours), and **an item that already has segments from any provider is skipped** — so learned intros fill the gaps the chapter provider leaves, rather than correcting it. **From 0.13.0 a learned intro or credits that cannot be right is refused** (a file chaptered by the clock, or an intro over three minutes), and the ones already kept were cleared once (§19, 27). | **M** |
| 5 | **Chapter names made once, shared everywhere** — names the app gives unnamed chapters with Apple Intelligence, kept per item on the server. | A shared, per-item document (not per person). | **S** after 1 |
| 6 | **Faster sign-in.** QR: the new device shows a QR code with the server address and Quick Connect code; a signed-in phone scans and approves. | **Needs no plugin.** Quick Connect's approval needs only the approver's own sign-in; the code is six digits and lives ten minutes. App-only work. *Approve from the dashboard* would need a page non-admins can open, which Jellyfin does not offer plugins — not recommended. | **S** (app) |
| 7 | **Session diagnostics** — the event log, readable by the person and their admin: "why did this leave Continue Watching?" | Falls out of Part 1 (§6.1); an endpoint and, later, a screen. | **S** |
| 8 | *(new)* **The home screen in one request** — Continue Watching, Next Up and the newest per library from one call. | The app makes several requests per server per launch today; the plugin can assemble the same answer from Jellyfin's own queries in one. | **M** |
| 9 | *(new)* **Find this media here** — given provider ids, this server's copy and the person's watch state in one call. | Makes the multi-server merge's look-ups (duplicates, the per-media override) one request per server instead of a search. | **S** |
| 10 | *(new)* **Undo Jellyfin's guess after an idle stop** — when Jellyfin's idle timer stops a vanished client at its invented position (§6.1), put the resume point back where the viewer really was, and take back a *watched* tick that only the invented position earned. | The plugin already knows both positions. It would be the first thing the plugin **writes into Jellyfin's own watch data** rather than only recording — a product call, so a switch on the settings page: off by default at first, on by default since 2026-11-14. Fixes resume-lands-late for every app on the server, not only JellyMold. | **S** |
| 11 | *(new, 2026-11-07)* **Black bars measured once per file** — the bars built into the picture of a widescreen film stored in a 16:9 frame (a Blu-ray remux of a 2.39:1 film is 1920 × 1080 with the bars as black pixels), so every app opens it already cropped, the first time too. The app finds them itself, but only about 8 seconds into a play, and its build of ffmpeg has no `cropdetect`. | Jellyfin's own ffmpeg (`IMediaEncoder.EncoderPath`, on both 10.10 and 12) looks at one keyframe at each of 8 points from 5% to 90% of the running time, and 8 more between them if three quarters do not agree; a taller picture than the majority's counts only if it is still there 30 seconds either side, a file whose shape keeps changing is not cropped, a dark frame with lopsided bars does not count, and bars under 2% are ignored (method 2, 2026-12-15; method 1 kept the smallest bars seen, so one stray frame could set them). The app follows the same rule. New files a few minutes after they arrive, anything an app asks for at once, the rest at night. Apps may report what they found, for a file not measured yet; the plugin's measurement always wins. | **S** |
| 12 | *(new, 2026-11-14)* **The stats page on the web** — each person's stats in any browser, at `/JellyMold/Stats` on the server's own address, laid out as the app's stats screen: the *Watched* card, streaks, films, series, recently watched and each year, with every film and series a level deeper. Only this server's history, where the app combines every server. | Built into the plugin (one page, a style sheet and a script, inside the assembly) and drawn from the API it already has, so its figures are the app's. Nothing to install; works behind a reverse proxy or a base URL. Rows open the item in Jellyfin's web client. Found from a link in everyone's Jellyfin menu, the dashboard's own item for admins, its address on the settings page, and a link in the app (the app's session). From 0.11.0 it includes what the person's app sends from other servers (§7a). | **M** |
| 13 | *(new, 2026-11-19)* **Ratings from other sites** — IMDb, Rotten Tomatoes (critics and audience), Metacritic, TMDb, Letterboxd, Trakt, Roger Ebert and MyAnimeList for each film and series, so JellyMold can show the one each viewer prefers, where Jellyfin keeps two at most. Fetched from MDBList, which gathers them in one answer, **with the server owner's own free key**. | A key, a nightly task, a table, one endpoint. Asked for by the app's own session. | **S** |
| 14 | *(new, 2026-11-19)* **Subtitles that keep time in CarPlay and HomeView** — for players that fetch every address themselves and draw Apple's subtitles, not Jellyfin's: CarPlay, Apple's HomeView, an Apple TV under AirPlay. Jellyfin's subtitle pieces all open with `X-TIMESTAMP-MAP=MPEGTS:900000`, right for MPEG-TS video and ten seconds out for the fMP4 video Apple's players are sent, so every line shows about ten seconds late. Jellyfin's own fix (PR #17299) is in no release yet, and 10.10 will never get it. The app fixes it with a relay on the phone; the plugin does the same on the server, as a backup and one more reason to install it. | Jellyfin's own master playlist, asked for inside the same request and changed only in its addresses; the plugin's own subtitle playlists, in 6-second pieces with the timing line set by the video's container. Asked for by the app's session, to a contract it built against at the same time. | **S** |
| 15 | *(new, 2026-11-22)* **The server's clock, for allowed hours** — Jellyfin keeps an account's access schedule (Parental control) in the server's local time and never says which zone that is; the plugin says, in `/Info`'s `Server.TimeZone`, so an app can warn before the hours end and say when they open again. Asked for by the app's session | One field, from `TimeZoneInfo.Local` (a Windows name converted to IANA), with the offset beside it | S |
| 16 | *(new, 2026-11-27)* **New episodes, for JellyMold's notifications** — Seerr says only that a requested show is complete, never that an episode arrived, so the app's *Each episode* switch needs the server to say. The plugin tells JellyMold's notification relay about new episodes of the shows somebody on this server requested through Seerr and asked to hear about each episode of; the relay sends their phones a notification. Asked for by the app's session, to a contract it built the relay to the same day. | A listener on new episodes, batched per series; three calls to the relay; a setting, on by default. The first thing the plugin sends off the server without an admin entering a key. | **S** |
| 17 | *(new, 2026-11-30; seasons from 0.13.0, §19, 28)* **Each person's ratings and short reviews** — half stars out of five and a few words of their own, which JellyMold turns into images to share, kept on the person's own server: private to them, there whatever device or app they use next, and in their export. Stage 2 of the app's three: the device and iCloud first, then Companion, then Trakt through Jellyfin's Trakt plugin. With it, whether the person is linked to that Trakt plugin, which its own calls tell only admins. Asked for by the app's session. | A table, four calls, the latest rating winning by when it was made; the Trakt link read from the Trakt plugin's settings in memory. | S |
| 18 | *(new, 2026-11-30)* **A person's record from other servers** — reviews and history are the person's, not one server's: their app sends what they rate and watch elsewhere to the server it prefers, which keeps it, matched to its own copies, and counts it (§7a). Asked for by the app's session. | Two calls, a table of server names, and matching a title to the library by provider ids. | S |

**Proposed order for Phase 3:** **1** (sync without iCloud, and the base for 2 and 5) → **10** (small, and it
fixes a real fault every app on the server has) → **4** → **3** → **2** → **5** → **8**. Idea 10 stays a switch
on the settings page, because it is the one feature that changes Jellyfin's own watch data.

---

## 17. What the app will change when it integrates

For the app's own sessions later — listed here so the contract is designed for them.

- **Send a play session id** (a new UUID per play), the media source id and `PlayMethod: DirectPlay` with
  start, progress and stop. Sessions are then matched exactly; Jellyfin's idle stops (which never carry one)
  can be told from JellyMold's own stops exactly; and Jellyfin's dashboard shows the play correctly too.
- **Playback speed has nowhere to go** — Jellyfin's reports have no field for it. The plugin does not need it
  (§5.1). If the app ever wants it on record, a small plugin endpoint can take it; not in v1.
- **Not the plugin's job, found on the way:** after the app is killed mid-play, Jellyfin's idle stop leaves
  the resume point 5 to 10 minutes past where the viewer was, and can tick a nearly-finished episode watched
  (§6.1). §16 idea 10 fixes it on the server for every app; until it lands, worth knowing in the app's own
  sessions.
- **Offline:** post client sessions to `/ClientSessions` *before* replaying the stop and the mark (§6.3).
- **The stats page:** use `/Summary` where `/Info` answers, and today's computation where it does not.
  Merge across servers on the provider ids every record carries, as now.
- **The cached copy** (`WatchStatsStore`) updates through `/Changes` instead of refetching.

---

## 18. Delivery

| Phase | What lands | Ends with |
|---|---|---|
| **0** | This document and the questions | Answers |
| **1** | 12.1's source read as 10.10.7's was (§14); scaffold from the template, building for 10.10 and 12; a script that loads a build into the local 12.1 server, and a Docker 10.10.7 server for the other build; recording of video, music and audiobooks (events → sessions → viewings); the database, migrations and backups; `/Info`, `/Summary`, `/History`, `/Changes`, `/ClientSessions`, `/Export`; the settings page; unit tests for every rule above; the plugin repository manifest and a first release; README; the OpenAPI contract | A manual test list and a changelog |
| **2** | Imports: Jellyfin watch state (and the deleted-items recovery if it proves out), Playback Reporting, files; Trakt and Simkl once their terms are settled | The same |
| **3** | The chosen §16 ideas, in the order proposed there | The same |

**Environment notes for Phase 1.** The .NET 10 SDK goes into `~/.dotnet` with Microsoft's install script, no
`sudo`; it builds both the .NET 8 and .NET 10 targets. The local 12.1 server is the everyday test bed (see
`CLAUDE.md`). Docker is needed only for the 10.10.7 build: the `docker` command here talks to OrbStack, which
is not running and needs starting (`open -a OrbStack`). Nothing touches JRDisk.

---

## 19. Decisions, and what is still open

### Decided 2026-10-30

1. **Name and home.** *JellyMold Companion*, in a public GitHub repository, `darkejon/jellymold-companion`,
   folder `JellyMold/JellyMold-dev/JellyMold-Companion` beside the app.
2. **Watch time in the app** is **credited time** for the headline: the full running time once the threshold is
   reached, otherwise the minutes actually watched. Actual time beside it.
3. **Completion follows the server's resume settings** (§5.2), so the stats agree with Jellyfin's tick.
4. **A tick without playing counts as watched and credits no time.** Time comes from actual watching — with one
   exception: the install-time import of everything already watched sets the baseline at running time (§5.3).
5. **A deleted Jellyfin user's history is kept**, marked deleted, with an admin button to remove it. *(The button was
   never built. Since 2026-12-16 a setting removes it instead, off by default: decision 35.)*
6. **Imports in v1:** Jellyfin's watch state, Playback Reporting and files. Trakt and Simkl after an email to
   each about their terms for a paid app.
7. **Music and audiobooks are recorded from v1**, in the same way as video (§6.6), for a possible JellyMold
   Music and JellyMold Books and for any other app.

8. **Every idea the plugin can deliver is in** (§16): the per-person store, quiz rounds and a household
   leaderboard, subtitles prepared ahead, learned intros as skip segments, shared chapter names, the home
   screen in one request, and undoing Jellyfin's idle-stop guess.
9. **The cutover is not movable by hand** (§8).
10. **A song counts as listened at half its length or four minutes heard**, whichever comes first — Last.fm's
    rule (§5.2). Its full running time is credited only at 90% (§5.3).
11. **Two builds, Jellyfin 10.10 and 12**, from one codebase (§13a).

### Where the build stands

- **Phase 1** (recording, the API, the database, the settings page), **Phase 2** (imports) and **Phase 3** (the §16
  ideas chosen: 1, 2, 3, 4, 5, 8 and 10) are built, as release 0.3.0. None is published yet.
- **How Phase 3 landed:** ideas 2 (quiz rounds) and 5 (chapter names) are agreed keys in the household store rather than
  features of their own, so the server stays a store and the app keeps its rules. Idea 10 applies Jellyfin's own resume
  rule to the real position, so it undoes the guess and never one of the server's settings. Idea 3 is a nightly task
  over newly added items, two hundred a night at most.
- **Not built from Phase 2:** the recovery of already-deleted items from Jellyfin's own watch data (§8.2). It reads an
  interface only Jellyfin 10.10 has, it can recover provider ids but never titles, and it needs a test against a real
  library with deletions in it. Worth doing once on JRDisk's copy of the data, with the maintainer, rather than as a
  feature — though JRDisk has since moved to Jellyfin 12 (by 2026-11-30), so only a copy of its 10.10 data from before
  the move could still be read. Trakt and Simkl sign-in wait on an email to each about their terms (decision 6).
- **Found in Phase 2:** Jellyfin keeps a book split into chapter files as one item per file in the book's folder, with
  no album; the folder is treated as the book. A preview runs the whole import and rolls it back, so its counts are the
  commit's.

### Decided 2026-11-07

12. **Black bars, §16 idea 11** — asked for by the app's own session. Measured by the plugin, and **reported by
    apps too** (the maintainer's choice): a report fills the gap until the plugin has measured the file, the plugin's
    measurement always wins, and two reports keep the smaller bar on each side, so a second opinion only ever crops
    less. On until switched off: it only reads the files, a keyframe at a time, at low priority, on one thread.
    Measured here at 0.7 s for a 1080p HEVC episode on the Mac mini, reading 12 small slices of the file, not all of it.

### Decided 2026-11-14

13. **Music and audiobook settings are hidden** from the settings page until an app plays them (§11). Both are still
    recorded, with the settings they had.
14. **Both *Helping Jellyfin* switches are on by default**: preparing subtitles ahead of time (§16 idea 3) and putting the
    resume point back after an idle stop (idea 10). A default only reaches a server whose settings have never been
    saved; one where they were saved off keeps them off.

15. **The stats page on the web, §16 idea 12**: the app's look, not Jellyfin's; **no quizzes** until the app's are
    finished; **admins can choose whose stats** to see, everyone else sees only their own; and **ways in** — the
    address on the settings page and a link in the app (a link under Jellyfin's sign-in form, added by an admin's
    button, was built and then dropped on 2026-11-16 for the menu link below). For admins (2026-11-16): **JellyMold
    Stats in the dashboard's menu**, as Playback Reporting has, showing the page inside the dashboard rather than
    leaving it. Also 2026-11-16: a **banner for the app at the
    top of the page** (its icon drawn from the app's own artwork and gradient; hidden for good once dismissed, in that
    browser), and the admin's choice of whose stats covers **every account on the server**, not only those recorded,
    starting with the admin's own. And **JellyMold Stats in everyone's Jellyfin menu**, on by default, which an admin
    can take away.

### Decided 2026-11-19

17. **Ratings, §16 idea 13**, asked for by the app's session. **The key is the server owner's**, entered on the
    settings page; JellyMold holds none. OMDb's terms allow personal, non-commercial use only and MDBList publishes no
    commercial terms, so one key for every JellyMold user would be commercial use with nothing allowing it, and would
    share one allowance between every server. Each owner's free key is personal use of their own library, as Jellyfin's
    own OMDb plugin is. **Offered to apps only once MDBList has accepted the key** (`/Info` lists `ratings`), so a
    mistyped key offers nothing; the app hides these sources until then and says how to get them. **Half the key's
    daily allowance at most**, since an owner may share it with other tools; a hundred titles a request (one request
    counts once however many titles it names, measured), so a large library takes a handful. Films and series only.
    Values on each source's own scale. Only titles' ids are sent to MDBList, never who watches what. The key is never
    logged: it travels as a query parameter, so the plugin uses its own HTTP client rather than Jellyfin's, whose
    handlers log addresses.

18. **Subtitles that keep time, §16 idea 14**, asked for by the app's session to a contract it built against at the
    same time (`docs/api.md`). Where `/Info` lists `hlsSubtitles`, the app hands the car the plugin's master instead of
    Jellyfin's and needs no relay on the phone.
    - **The master is Jellyfin's own, not rebuilt.** A request to the plugin's master is handed to Jellyfin's own master
      endpoint inside the same request — the path changed, the query not — the way the stats menu link reaches the web
      client's `config.json` (§16 idea 12). So Jellyfin signs the caller in from the address, makes its own checks, sees
      the caller's own address (which decides the extra lower-bitrate variant it offers remote players), and writes its
      own master. The plugin changes only the addresses in it: each subtitle rendition points at the plugin's subtitle
      playlist, and every other relative address (the video playlists, trickplay) back at Jellyfin's own, untouched.
      **Not proxied over HTTP to the server itself**: that needs an address the server can reach itself at (HTTPS, the
      addresses it is bound to, a base URL), and Jellyfin would see the plugin as the caller instead of the car.
    - **The subtitle playlist and its pieces are the plugin's.** 6-second pieces — better than Jellyfin's 30 in the
      CarPlay Simulator: lines appear sooner, and settle faster after a scrub. The cues come from Jellyfin's own subtitle
      encoder, at their times in the video, so the plugin keeps no copy (and §16 idea 3 has them ready). The timing line
      is **set, not adjusted** — `MPEGTS:0` for fMP4 video, `MPEGTS:900000` for anything else, as Jellyfin's fix does — so
      it stays right once Jellyfin ships its fix. (On 10.10, fMP4 video begun mid-film needs one more thing: #20.)
    - **Signed in from the address alone**, because the car sends no header: the token Jellyfin's own addresses carry,
      written on as `ApiKey`, which both builds read (§14). The item must be one the caller can see — Jellyfin's check on
      its own subtitle playlist, made here on every piece too, where Jellyfin's pieces need no sign-in at all.
    - **Relative addresses throughout**, so it holds behind a base URL or a reverse proxy: checked behind `/jf` on the
      10.10 test server.

19. **Updates are finished for the admin (§13a).** Jellyfin installs the plugin's new versions by itself but never
    restarts for them, and the maintainer, like most owners, restarts JRDisk only when something goes wrong: months on
    an old version, with no sign that a new one is waiting. So:
    - **The plugin restarts Jellyfin for its own update, on by default**, in quiet hours on the server's clock: from
      **04:00** for three hours, a time an admin can change on the settings page. Only while nobody is playing (paused
      counts) and none of Jellyfin's scheduled tasks is running; otherwise it tries the next night. **Once per
      version**: the version is written down before the restart, and if it is still waiting afterwards the plugin says
      so and does not try again. Only for its own update, though the restart finishes any other plugin's that is
      waiting too. Each restart goes in Jellyfin's activity log.
    - **Never with Playback Reporting installed**, on either build: on 10.10.7 Jellyfin's own restart then stops the
      server, and on a NAS nobody starts it again until morning or later. On 12 this is not tested yet, so it is held
      back there too. Such a server gets the notice alone, which says to restart Jellyfin where it runs.
    - **A notice while an update is waiting**: at the top of the settings page, and in `/Info` (`Update`) for the app to
      show admins. It says which version is waiting and when the plugin will restart for it, or why it will not.
    - Jellyfin's own restart, not the process's: a plugin cannot restart the process, and the in-process restart loads
      a version from the catalog (tested on 10.10.7 and 12.1). Waiting three minutes after the server starts, and
      looking every five.
    - **A version waiting is read as Jellyfin's API reports it** (`LocalPlugin.GetPluginInfo().Status`), not from its
      saved manifest: Jellyfin 12 marks it in memory only (`RestartRequired`), leaving the saved status as it was, so
      reading the manifest found nothing waiting on 12.1. Both builds read it the same way.

20. **Subtitles that keep time after a resume, on 10.10 (#18).** Found by the app's session on JRDisk: Planet Earth
    resumed at 3:30 in the car, and no line showed. Jellyfin restarts its video job whenever a player asks for a piece
    far from the one being written — a resume, a jump of more than about 24 seconds — and begins it at the keyframe
    before that piece. On 10.10 the new job's fMP4 clock reads zero there, so `MPEGTS:0` puts every line late by
    however far into the film the job began. 12.1 keeps the film's time (a job begun at 3:29 writes 209.2 s, measured)
    and MPEG-TS keeps it on both, so only fMP4 on 10.10 changes.
    - **The job says where it began; the plugin reads it there.** Each job writes an empty edit at the head of its video
      track in its init piece, exact to the keyframe: 305.000 s for a transcode asked to begin at 306 s, 445 s for one
      asked for 450 s (10.10.7). The piece's timing line becomes `MPEGTS:0,LOCAL:<that time>`. **Not worked out from
      the playlist**, the way the app's relay first did: a job begins at the keyframe *before* the piece asked for
      (Jellyfin seeks fMP4 with `-noaccurate_seek`), so a piece's place in the playlist less its clock is out by up to a
      keyframe interval — 5 s in that second case, up to 10 s in a typical film.
    - **Found by the play session**, which the plugin's subtitle addresses now carry: Jellyfin keeps one video job per
      play session, with its files in the transcode folder. Only a job for the same version of the video is read.
    - **A piece waits for its job**, up to 8 seconds: after a jump the car may ask for subtitles just before the video
      that makes Jellyfin begin again. A piece is answered once a job covers it — begun before the piece ends, and
      written to no more than 24 seconds short of it, the lead Jellyfin gives a job before starting another. Measured
      on 10.10.7: 2.5 s after a resume, at once while playing on. A piece no job covers (from before where the video
      began) waits the 8 seconds and takes the session's job as it is; the car plays nothing from there.
    - **Jellyfin 12 is left as it was**: its build reads nothing.

### Still open

16. **§16 idea 9, "find this media here"** — given provider ids, this server's copy and the person's watch
    state in one request, for the multi-server merge. Small; left out of the list by mistake.
17. **Ratings from Trakt, into reviews (§16 idea 17).** The app's plan settled on *to Trakt only* on 2026-11-30
    (`../JellyMold/docs/ratings-and-share-cards.md`, the maintainer's choice); kept here for if it is reopened. Ratings go
    to Trakt through Jellyfin's Trakt plugin, which has no call that reads them back.
    - **What it would take**: Companion calling Trakt's `GET /sync/ratings` for each linked person, now and then, with an
      access token and a client id, and taking each rating into their reviews by the latest-wins rule (Trakt keeps a
      `rated_at`; it has no words to bring). A Trakt client, a task, and a setting: **S** to **M**.
    - **Borrowing the Trakt plugin's token and client id** is the only way that needs nothing from the person. Trakt's
      API Use Policy (developer.trakt.tv/docs/api-use-policy, updated 2026-10-20, read 2026-11-30) never names client
      ids, but counts "giving other services access to Trakt through your app's credentials" as not permitted, asks
      that nobody "use another person's credentials", and has each app create its own API app and send its own
      `trakt-api-key`. Read plainly, that rules it out, for the Trakt plugin's side and ours alike. It would also break
      the Trakt plugin: Trakt's refresh tokens are single-use, so a refresh by Companion would sign the Trakt plugin
      out.
    - **Companion as a Trakt app of its own**, each person linking it with Trakt's device code as they link the Trakt
      plugin, is within the terms (paid apps may use the API: "You can use the Trakt API in free or paid apps"). But a
      connected app counts against a free account's *Community Apps* limit — one app, by reports
      (`../JellyMold/docs/watch-logging-services.md`); Trakt's pages give no number — so for most people the one slot
      is already the Trakt plugin's, and the second needs Trakt VIP. Trakt's Developer Premium exempts an app from
      that limit, at a cost to the developer.
    - **Asking for a read call in the Trakt plugin** (a pull request upstream) is the third way: slow, and not ours to
      decide.
18. **Sharing reviews within the household (§16 idea 17).** Not asked for, and not built. Room is left for it: as for the
    quiz leaderboard (§16 idea 2), an opt-in per person, off until they say so, in a table of its own, and a read of
    everyone's who shares for one item (`GET /Items/{itemId}/Reviews`, plural). Nothing in `reviews` would change.


### Decided 2026-12-19

36. **Importing a household's history from Plex, by the admin** (§8.7; the maintainer's call: *"let make option 1"*).
    Of the two ways scoped, this one first: the admin signs in with Plex on the settings page, chooses the server, checks
    which Plex account goes to whom, and imports everyone's plays at once. It covers the usual move, a household
    switching from Plex to Jellyfin, takes four steps of one person and none of anyone else, reaches Plex's managed
    profiles, which cannot sign in for themselves, and needs nothing in the app.
    - **The other way, later**: each person signing in with Plex in JellyMold and bringing their own, which also reaches
      a friend's Plex server (Plex lets anyone read their own plays) and their Plex ratings. It would reuse this
      import's reading and matching.
    - **Plays after the cutover are kept** (§8.7), the one import where they are: another server's plays are not
      recorded here live.
    - **The Plex token is never kept**: memory only, an hour unused at most, and ended at Plex when it is forgotten.

### Decided 2026-12-16

35. **A deleted account's history can be removed, when the admin chooses it** (the maintainer's call: *"A setting, off by
    default"*). Asked for for the VirtueApps test server, where accounts are made and deleted often, so that the history
    of people who have gone does not pile up there. Decision 5 still holds by default: a deleted account's history is
    kept, marked deleted. The setting takes the place of the button decision 5 planned, which was never built.
    - **The setting**: *Remove a person's history when their account is deleted*, under Keeping, off. When it is on,
      Jellyfin's user-deleted event removes everything kept for the person at once. Starting the server, saving the
      settings and the nightly backup task remove it for accounts already marked deleted, so turning it on clears those.
    - **What goes**: viewings, plays and their progress samples, events, Jellyfin's watched state as last seen, the
      person's imports, ratings and reviews, quiz scores and sharing, the app's documents, and the `users` row. Titles
      only their history named (an import's or another server's: `media.origin` set) go, with their keys and fetched
      ratings; library titles stay. Another server's name goes once no viewing names it. Their rows are taken out of
      imports made for everyone (Playback Reporting, Jellyfin's watched state), previews and committed ones alike, so
      committing one later cannot bring them back. `DeletedAccounts.Remove`, in Core; a test searches every table for
      the person's id afterwards.
    - **What stays**: skip segments, black-bar reports and household documents the person sent, with their id cleared
      (`updated_by`, `reported_by`). The event `user-removed` says how much went, not whose it was.
    - **Deletions the event missed**: the nightly task treats anyone recorded whom Jellyfin no longer has as deleted, so
      an account deleted while Jellyfin was restarting is caught, and so is history an import brought in for an account
      Jellyfin no longer has. Never when Jellyfin lists nobody, which would mean its list could not be read.
    - **Backups** keep a copy until they are pruned: up to five weeks at the default seven daily and four weekly. The
      copies made before a migration are kept for good (§10.2), as before. Restoring a backup brings the history back
      until the nightly task, a restart or a save of the settings removes it again.
    - **Hard rule 6 in `CLAUDE.md`** (history is never deleted by the plugin) names this as its one exception: the
      admin chooses it, and the plugin carries it out.

### Decided 2026-12-11

33. **How the server is reached from outside, for JellyMold's Remote access page**, asked for by the app's session at the
    maintainer's request. The page has three ways in per server, a remote address typed by hand, Tailscale and WireGuard
    built in, and races them away from home; it could not tell "remote connections are turned off" from "not answering",
    or check a WireGuard configuration against the server's network. `GET /RemoteAccess` (`docs/api.md`) says what the app
    cannot see from outside; `/Info` lists `remoteAccess` (release 0.18.0).
    - **Read as Jellyfin reads it.** Both builds read the same `NetworkConfiguration` (`GetNetworkConfiguration()`, read
      from 10.10.7's and 12.1's source, which agree), so there is no difference between them. The published addresses
      are parsed as Jellyfin's `NetworkManager` parses them, and one given at startup (`JELLYFIN_PublishedServerUrl`,
      read from the host's configuration) replaces them, as it does in Jellyfin.
    - **Remote connections off is a 503 with an empty body**, for every request from outside `LanNetworks`, sign-in
      included; a request with no sign-in to an endpoint that needs one gets 401 first (checked on 10.10.7 by making the
      Mac count as outside; in 12.1's source). So the app learns the setting at home and keeps it.
    - **Who counts as on the LAN is given too** (`LanNetworks`), and whether an address filter is on: with remote
      connections off, a request to the server's own Tailscale address is refused, because `100.64.0.0/10` is not a
      private range, while one through a subnet router or a WireGuard server that translates addresses arrives from the
      LAN and is let in. The filter's own addresses are not given.
    - **The server's networks leave out bridges to containers and virtual machines**, by name (Docker, libvirt, LXC,
      Kubernetes' network plugins, VirtualBox, VMware; macOS's `bridge100` and up, which OrbStack has on the Mac mini; WSL's
      and Hyper-V's own switches), and loopback, link-local and the Tailscale range. Jellyfin's own list of virtual
      interfaces is not used: its default, `veth` in any case, also takes Windows' `vEthernet (…)`, which can be the real
      network. Each network is given with the server's address on it, since a WireGuard `AllowedIPs` of that one address
      is enough.
    - **Tailscale is an address in `100.64.0.0/10` on Tailscale's interface or on one holding that address alone**, so a
      carrier-grade NAT address on an ordinary network is neither Tailscale nor a local network. Its MagicDNS name only
      where the server's resolver gives it, by a reverse lookup of at most two seconds, remembered ten minutes.
    - **A container** is told by any of Docker's, Podman's or systemd's marker files, a `container` or Kubernetes
      environment variable, a runtime in `/proc/1/cgroup`, or `/etc/hostname`, `/etc/hosts` or `/etc/resolv.conf`
      mounted in from outside, which is what shows it under cgroup v2. A host running containers is not one: its mount
      table lists theirs, but none over its own `/etc`.
    - **Any signed-in person may ask**, not only admins (the maintainer's call, the same day: *"Anyone signed in can read
      it"*): everyone in a household sets up their own phone, nothing in it is about an account, and Jellyfin's
      anonymous `/System/Info/Public` already gives the LAN address, and the external published address to a caller from
      outside.

34. **Tailscale is asked directly** (the maintainer's call, the same day: *"Ask Tailscale directly"*). JRDisk has
    Tailscale installed, but 0.18.0 reported none there: on DSM 7 the Tailscale package runs in userspace mode, with no
    network interface, unless an admin runs its `configure-host` step as root (its start script adds
    `--tun=userspace-networking` when `/dev/net/tun` is missing). Most Synology owners will be the same.
    - **Companion reads Tailscale's status through its local API**, the socket Tailscale's own `tailscale status` uses:
      `GET /localapi/v0/status?peers=false`, with the host `local-tailscaled.sock`. The sockets tried are Tailscale's own
      defaults (`paths.DefaultTailscaledSocket`): a Synology under DSM 7, then DSM 6, a QNAP, Linux, and the open-source
      tailscaled on macOS. A socket whose folder is not there is no Tailscale. Two seconds at most, remembered a minute.
    - **Reading is open to any program on the computer**, from Tailscale's source: the socket is made `0666`, and on
      Linux and macOS any local caller on it may read (`ipnserver`); changing anything needs root or Tailscale's
      operator. On a Synology, Tailscale's package runs as its own user, `tailscale`, and Jellyfin's package user can
      reach the socket's folder (`/var/packages/Tailscale/var`): 0.18.1 read Tailscale's status on JRDisk, under DSM 7,
      on 2026-12-12. Where a server's Jellyfin cannot, why is logged once.
    - **Tailscale's answer stands when it gives one**: connected with an IPv4 address, that address and its MagicDNS
      name; not connected, no Tailscale, whatever an interface holds. Only when no Tailscale answers are the interfaces
      looked at, as before (decision 33).
    - **`Userspace`** says Tailscale has no interface (its `TUN` is false; for a Tailscale too old to say, no interface
      holds its address). The app needs it because a visitor over Tailscale may then reach Jellyfin from the server
      itself, which Jellyfin counts as local, so "remote connections are off" would be the wrong reason to give. That
      is likely from Tailscale's design and not yet tested.
    - Nothing else in the status is used. The status names the tailnet's owner; Companion keeps only the address, the
      name and `TUN`, and never logs the status.

### Decided 2026-12-10

32. **Periods, sharing, a calendar and a chart on the stats page on the web (§16 idea 12)**, the maintainer's request:
    the page does what JellyMold's stats page and watch history have done since 2026-12-03 and 2026-12-08, taken from the
    app's own code and its session's account of it. Their calls: **the calendar and the chart on a page of their own**,
    *Watch history*, reached from *Recently watched*, as in the app; and **the share card offers ratings, top shows,
    latest films and streaks**, the app's switches without its quizzes, which the web page does not have.
    - **Periods: This month, This year, All time**, and Last year from 1 to 14 January, for the whole page, remembered in
      the browser. The calendar's month and year so far, from midnight in the viewer's own time zone. The plugin counts
      them, so the rules are in one place and tested: `Summary`, `Films` and `Series` take `From` and `To`. Each viewing
      falls in a period by one date, when it finished or else was last watched, and everything is then counted as for
      all time, except **a series' progress, which is always its whole**: the app's rule (`StatsPeriod.swift`,
      `WatchStats.swift`).
    - **The calendar and the chart** read `GET /Days`: each 04:00-to-04:00 day with a film or an episode on it, each title
      once a day, as the app's `dailyHistory` has it. A month's calendar with each day's posters stacked like a closed
      hand of cards; a bar chart of how many things were watched each day of a month or each week of a year, its arrows
      skipping empty months and years. Under each, what the month or year adds up to: films, shows and episodes, how
      many a week, and how that compares with the usual week. An All / Films / Shows choice for both.
    - **Sharing makes a picture in the browser** (a canvas, laid out as the app's `StatsCard` and `HistoryShareView`) and
      offers it three ways: the system's share sheet, copying it, and saving it. The first two need a secure address
      (https, or the computer's own), so on a server reached by plain http — JRDisk on the network — **Save image is the
      only one**. The posters on a calendar's picture come from Jellyfin's own address, as the page does, so nothing else
      is loaded.
    - **One person at a time** (the maintainer's rule, the same day): every figure on the page, statistics and ratings
      alike, is the person chosen in the bar's picker, with no combined or household view beside it. The page had none;
      what it did have was a race, a slow answer for the person chosen before being drawn after a quick one for the
      person chosen since. Each request now names its person once, at its start, and nothing is drawn for someone who is
      no longer the one chosen.
    - **The maintainer's words, the same day, as the app's** (its `ffcf234`): a whole programme is a **show**, then its
      **seasons** and **episodes** — never "series", "programme" or "TV" on the page, and "show or film" where it can be
      either. *Shows finished*, *Shows*, *Top shows*, *All · Films · Shows*. 0.16.0 said series and TV; 0.17.0 says
      show. The API's names (`Series`, `SeriesRow`) are code and stay. **Movie, never film** (the maintainer's call later the
      same day, reversing the app's long use of "film"): every word Companion shows a person — the stats page, the
      settings page, the scheduled tasks, the import's notes, the messages an app may show — says movie; ids, anchors,
      the API's names (`Films`, `FilmRow`) and log lines do not change.
    - **Include unfinished** (the maintainer's call, the same day, as the app's `HistoryUnfinishedToggle`): a switch
      under the summary beneath the calendar and the chart, on by default. On, it counts every film and episode started,
      as the calendar and the chart show them; off, only those finished on their day, as the stats count — and the
      usual week the same way, like with like. The note under it says why the two differ. It shows whenever the month
      or year has anything, so switching it off cannot take it away; the picture to share follows it. `Days` says
      `FinishedThatDay` for it: a viewing of the title reached the end on that day.
    - **The weekly rate counts a finished month's days as they are**: November is 30 days. The app's
      `HistorySummary.weekly` counts the day after the month's end as well (31 for November), so a finished month's rate
      there is a little lower than here; told to the app's session.

### Decided 2026-12-09

31. **Letterboxd ratings and reviews (§8.5)**, the maintainer's request: the Letterboxd import, which brought in only
    history, brings in each film's rating and review too. Their calls, after the options were set out:
    - **The export as it comes.** The zip letterboxd.com gives, read whole — history from the diary (and the watched
      list, for films the diary never logged), ratings from `ratings.csv`, words from `reviews.csv` — in one import
      with one preview; or any one of those files alone. `ratings.csv` and `reviews.csv` add no history: their dates
      are when a film was rated, and read as viewings (as one of them alone was before) they made some up.
    - **One rating a film**, as every review here: its current stars, with its newest review's words, rated at the
      later of the two dates. The latest rating wins, as with any review, so one made in JellyMold since stays.
    - **Words kept whole, however long** (the maintainer: *"import the reviews however long they are"*). The limit
      here is raised from 700 to 100,000 characters, a guard only, for every way a review arrives — so a person's
      long review reaches their other servers too, the app fitting what it sends to `/Info`'s `Reviews.TextCharacters`.
      **JellyMold shows the first 700**, and still lets a person type 700: the app's change, passed to its session.
      Because a device may hold only 700 of a longer review (the app's iCloud copy is cut to fit iCloud's 1 MB), **words
      cut short by JellyMold, sent back, keep the whole words here**: the same rating and `RatedAt` with words that are
      the start of those held; or (0.15.1, the app's session finding the gap) new stars with a newer `RatedAt` from a
      device that has not yet read the whole words, when those held are longer than 700 characters and the words sent
      are their start ending in "…" — JellyMold's own cut — or exactly their first 700, which a build before 0.15.0
      kept. A person cannot type either, as the editor does not show a long review's words to cut. Formatting tags in a review
      (Letterboxd keeps bold, italics, links and quotes as HTML) are taken out, and the words are one paragraph, as
      every review's are.
    - **Reviews with no stars**: a rating needs half a star, so they are left out and counted, and the preview offers
      to bring them in at half a star (the maintainer's choice, over leaving them out or allowing a review without a
      rating, which would change the API and the app).
    - **Films not found by title are looked up on TMDB**, through the server's own TMDb provider (decision 29), four at
      a time, for up to four minutes a preview: one found is matched to the library by its id — it is here under
      another title — or kept with TMDB's ids, so a rating of it meets the library's copy once there is one.
    - **Undo takes the ratings back** — deleted as the person's own deletion would be, a marker their devices hear of —
      unless the person has rated or deleted them since. Each review remembers the import that wrote it (schema 8 adds
      `reviews.import_id`, cleared when the person rates or deletes it themselves, and `imports.review_candidates`), and
      the marker an undo leaves still names the import, so importing the same file again brings the ratings back. A
      rating the import replaced is not put back: an older one the person made, which the import's newer one won over.
    - **On the settings page only**, for anyone, by an admin, as the other file imports are (decided 2026-11-14: no
      import choices in the app).

### Decided 2026-12-08

29. **Titles outside the library, through the server's own TMDb provider**, asked for by the app's session to a
    contract it built against at the same time (`docs/api.md`, *Titles outside the library*). JellyMold lets a person
    rate a film or show they watched elsewhere, and until now found such titles only through Seerr. The maintainer's
    call: the plugin offers the search, through the TMDb metadata provider Jellyfin itself uses for *Identify*, so an
    app needs no Seerr and no TMDB key. `/Info` lists `titleSearch` (release 0.14.0, provisional).
    - **Any signed-in person**, no admin rights: it reads nothing of the server's and keeps nothing. The server's own
      key and metadata language are used, and Jellyfin's hour-long cache answers a repeat, so a household searching the
      same title costs TMDB one request.
    - **Jellyfin's own TMDb search providers, asked directly**, not through `IProviderManager.GetRemoteSearchResults`
      (which the contract first named): that call logs a provider's failure and answers an empty list, so "TMDB could
      not be reached" would read as "nothing found", and the contract asks for a 503. The providers are Jellyfin's own
      instances, found as `GetRemoteSearchResults` finds them for a title in no library, disabled ones included on 12
      (`GetMetadataProviders(…, includeDisabled: true)`, so a library with TMDb turned off does not matter). 10.10 has
      no such overload; there TMDb is found unless it is turned off server-wide, and `titleSearch` is left out if not.
    - **Films and shows searched at the same time; one failure is a 503 for the whole search**, never half an answer.
      Each list in TMDB's order, interleaved rank by rank (film first), and a title named exactly as searched moved to
      the front, so *farscape* gives the show before the documentary.
    - **Seasons from the show itself**, `TmdbClientManager.GetSeriesAsync` by reflection as the new-episodes notice
      already reads it (decision 26): one request gives every season's number, name, air date and episode count. Asking
      the season provider once per season number until a miss, the other route considered, costs a request a season and
      stops early at a gap in the numbering.
    - **Dates as the day TMDB gave.** Jellyfin's provider reads TMDB's bare date as the server's local midnight and
      converts it to UTC, which moves it to the day before on a server east of Greenwich (a 1 January film gets the year
      before). The plugin turns it back into the server's own time and answers the day at midnight UTC.

30. **A play that starts past the end earns no viewing of its own** (reported by the maintainer: *Better Man* and *Sol
    Levante* each read as watched twice in JellyMold, each seen once). The cached history showed, a fraction of a
    second after the real viewing's last activity, a second "viewing" that played for 0.15 seconds, played nothing
    (`ActualSeconds` 0), started at the end and was completed *by position*, crediting the full running time a second
    time. It is the end of a finished play reported once more (the player closing after the credits); how it slipped
    past §5.4's trailing join is not known from the app's copy alone. Two guards that do not depend on the path:
    - **Completion by position needs a play that got there** (§5.5): a session that *started* past the completion point
      is complete without having reached it, so it earns no viewing on that ground (`Completion.StartsPastCompletion`).
      Seeking to the end within a play still completes it; music, judged by time heard, is untouched.
    - **A tick that comes with such an echo adds nothing** where the thing already has a finished viewing (the event
      log says `echo-mark-ignored`), rather than adopting the echo as "a short play the tick vouches for".
    Viewings already recorded this way stay in the database; JellyMold leaves them out when it counts (a finished viewing
    that played under a second and began within seconds of another viewing of the same thing).

### Decided 2026-12-02

27. **Learned intros and credits that cannot be right (§16 idea 4)**, asked for by the app's session the same day.
    *Yellowjackets* is chaptered every ten minutes, so JellyMold's rule (a chapter the same length every episode is the
    title sequence) took S1E1's second chapter for the intro and published 601–1202 s here, which Jellyfin then gave
    every app in the house. The app is fixed on its side; the plugin holds what it already sent.
    - **The rule is the app's own** (`IntroDetector.isChapterGrid` and `maxLength`, 2026-12-02), in Core as
      `SegmentRules`, so the two agree: a file is a grid when its chapters, the last left out, number at least three and
      three quarters sit within 10 s of their median. *Changed 2026-12-03, in the app and here line for line:* the run of
      chapters at the end shorter than the interval (the upper median) by more than 10 s is set aside too, before the
      count of three. The real *Yellowjackets* files end in two short chapters after five of ten minutes, five alike in
      seven, so the first rule passed them; 0.13.0's cleanup on JRDisk removed their intros only as too long, and a
      learned credits segment on them would have stood. On a grid the chapter lengths say nothing, for the intro and the
      credits alike (the last chapter, the grid's remainder, is steady too). A learned segment (`source` `learned`, all
      JellyMold has ever sent) is bad when it is an intro or credits on a grid file, or an intro over 180 s. Segments
      from any other source are not judged.
    - **Refused on `POST /Segments` from 0.13.0**, so an older app cannot put one back. **One bad segment refuses only
      itself**, listed in `Refused` with its reason; the rest of the batch is kept, because a batch is a season's worth
      and the good items in it should still get their Skip button. A malformed segment still refuses the batch, as
      before.
    - **Cleared once on upgrade**, in code rather than a migration: it needs each item's chapters from Jellyfin, and a
      migration only adds (§10.2). Thirty seconds after the server starts, the learned intros and credits are judged by
      the same rule, the bad ones deleted, Jellyfin's copies dropped (as the admin's `DELETE` does) and each removal
      logged with the item, the kind and its times; `meta` records that it ran, so it never runs again. An item gone
      from the library is judged on length alone. Every other segment, and all history, is left alone. JRDisk, which
      holds the real one, cleans itself when it updates.
    - Checked with `tools/segment-check.py`; `tools/make-test-media.sh` makes *Clock Show*, chaptered every two
      minutes, for it.

28. **Seasons rated (§16 idea 17)**, asked for by the app's session the same day: its rating sheet has Episode,
    Season and Show tabs, and shows Season only where `/Info` lists `seasonReviews`.
    - **A season is a kind of its own** (`Season`), kept in `media` only for a review, as a series as a whole is. Its
      keys are its series and its number (`tvdb-series:73244|s03`, Specials `s00`) and its own ids
      (`tvdb-season:…`): a season's own provider ids are never taken for the show's, since TVDB numbers seasons and
      series from different counters.
    - **By id** as other items, through Jellyfin's own check that the person can see it. **By title**, found in the
      library by its own ids or by its series' ids and its number, never by name; else kept as a title from elsewhere.
      One review a season, moved onto the library's copy when next rated, as §7a does for the rest.
    - **Never a viewing**: nothing reads a review as watching. Stats are built from `viewings`, which a review never
      writes; the export lists it as a review. Companion sends no ratings anywhere, so nothing to keep seasons from
      Trakt here: the app sends Trakt ratings itself, and its own session decides about seasons.

### Decided 2026-12-01

26. **Each season's length in the new-episodes notice (§16 idea 16)**, asked for by the app's session the same day.
    The maintainer was told "Episodes 1 to 10 of season 1 are ready to watch" for the whole first season of
    Yellowjackets, and read it as possibly the start of a longer season. The library knows only what has arrived, so
    only the plugin can find out how long a season is; the maintainer chose looking the length up over guessing it from
    the library. The relay was changed first (`seasonLengths` and `episodesLine` in
    `../JellyMold/services/push-relay/src/index.ts`): with a length it says "Season 1 is ready to watch, all 10
    episodes", or "Episodes 1 to 5 of 9 in season 2"; without one, as before.
    - **What is sent**: `seasons`, `[{ "season": 1, "episodes": 10 }]`, beside `episodes` — the season's total, not the
      batch's count. Seasons above 0 only (no specials), whole numbers up to 1,000 (all the relay reads). A season whose
      length is unknown is left out, and with none known there is no `seasons` at all. The relay counts a season whole
      when the batch holds every number from 1 to its length.
    - **The length is TMDB's, asked of Jellyfin's own TMDb client.** `TmdbClientManager` comes with Jellyfin on both
      10.10 and 12 and is registered as a singleton; its `GetSeriesAsync` answers TMDbLib's `TvShow`, whose `Seasons`
      each have an `EpisodeCount`. So the plugin holds no TMDB key, has no setting for it and ships nothing (rule 5): the
      server's own key is used, Jellyfin's or the admin's, and a series Jellyfin refreshed in the last hour is answered
      from Jellyfin's cache without asking TMDB at all.
    - **Reached by reflection**, as the Trakt plugin's settings are (decision 24): `MediaBrowser.Providers` is not one of
      the packages a plugin builds against. `GetSeriesAsync` gained a `countryCode` between 10.10 and 12, so arguments
      are matched by name; TMDbLib 2.2.0 (10.10) and 3.0.0 (12.1) name the season fields the same. A client of another
      shape gives no lengths and one warning in the log. The reading is in the core library (`TmdbSeries`), tested
      against copies of both versions' shapes; only finding the client is in the adapter (`SeasonLengthLookup`).
    - **Asked only for a show somebody wants**, once its batch is about to go and after the relay's list: TMDB hears
      about no other show, and hears only its TMDB id, as when Jellyfin refreshes it.
    - **Not for a series shown in another order** (DVD, absolute, a TMDB episode group: Jellyfin's `DisplayOrder`):
      TMDB's seasons are its aired order, so their lengths would not be the library's seasons'.
    - **A doubtful length is left out**: one shorter than an episode number the library or the batch already holds in
      that season, where TMDB numbers the season differently from the files (a split season, say). A wrong "all 10
      episodes" is worse than none.
    - **Missing-episode placeholders second.** Jellyfin makes none itself; a plugin such as TVDb's does. Where a season
      has any, its highest number, file or placeholder, is its length; a season with none says nothing (it may be
      complete, or nothing listed it).
    - **MDBList not used**: its documentation shows no per-season counts, a lookup would spend the owner's allowance,
      and only servers with a key could have one, where Jellyfin's TMDb client is on every server.
    - **Bounded**: TMDB is given ten seconds. A lookup that fails or takes longer leaves the lengths out, and the batch
      goes without them.
    - **A double episode** (one file holding `S01E01-E02`, Jellyfin's `IndexNumberEnd`) is an entry for each number it
      holds, the same title and id in each, so nine files and ten episodes read as whole. This changes the wording
      without lengths too, for the better: a count counts episodes, not files, and a batch of one double episode reads
      "Episodes 1 to 2 of season 1" rather than its title. At most ten numbers a file.
    - **The relay is the maintainer's to deploy**, in either order: the live relay ignores `seasons` until then, and an
      older plugin sends none.
    - The README and the setting's description say the length is sent, and where it is looked up.
    - Checked on both test servers against a stand-in relay, each notice put through the relay's own wording (the
      manual tests, 2026-12-01), and against both versions' own `MediaBrowser.Providers.dll` and `TMDbLib.dll`.
    - Release 0.12.0, 2026-12-01, the maintainer to try it against the live relay.

### Decided 2026-11-30

25. **A person's record from other servers, §7a**, asked for by the app's session the same day: the maintainer's
    rule is that statistics and reviews are the person's, not the server's. `/Info` lists `reviewsByTitle` and
    `otherServerHistory`; without them the app goes on as before. Release 0.11.0, when the maintainer says.
    - **Two calls.** `POST /Reviews` takes up to 200 ratings of titles described as another server gave them, by the
      rules of `PUT /Items/{id}/Review`. `POST /History/OtherServers` takes up to 500 entries of one other server's
      history (its `HistoryEntry` shape, which the app already decodes) and removals. Batches, because a device's first
      sync sends everything it holds, and per-entry results, as `/ClientSessions` answers.
    - **Matching** a title to this library by provider ids, through Jellyfin as the person sees the library, looked
      up before the write so the recorder's thread never waits on the library; else to one kept here; else kept new
      (`origin` `elsewhere`). Never to a library item the person has no history of and Jellyfin did not find for them.
    - **One review a title**, found by provider ids whichever copy or server it was made on, moved onto this library's
      copy when next rated (the question the app's session left open: yes, it attaches). Reads find it straight away.
    - **Counted in this server's own stats** — summary, stats page, streaks, years, export — as imported history from
      Trakt or Letterboxd already is, following the maintainer's rule. *A product call made here; the other way is one
      filter: keep them in `/History`, `/Changes` and the export, and leave them out of the counts.*
    - **No admin switch**: anyone this server records may send their own, as anyone may import a Trakt or Letterboxd
      file of history from anywhere. *Also a product call; a switch would be small.*
    - **This server's own record wins** over another's account of the same viewing (within 12 hours), and a tick with no
      date counts only where there is no viewing of the title here, so nothing counts twice.
    - **Undated ticks** at the epoch, given out as `0001-01-01` (Swift's `distantPast`, what the app sends) with
      `Undated: true`, in no year or day, because `started_at` cannot become nullable (§10.2).
    - **Schema 7** adds `other_servers` (each server's name as last told); nothing else changes shape.
    - Checked with `tools/elsewhere-check.py` on both test servers.

24. **Each person's ratings and short reviews, §16 idea 17**, asked for by the app's session as stage 2 of its three
    (`../JellyMold/docs/ratings-and-share-cards.md`). `/Info` lists `reviews`; the app's *Keep ratings on {server}*
    waits for it.
    - **Called reviews**, not ratings: `/Items/{itemId}/Ratings` is other sites' (idea 13). `GET`, `PUT` and
      `DELETE /Items/{itemId}/Review`, and `GET /Reviews?Since=` for keeping a device in step.
    - **Half stars × 2, 1 to 10**: Trakt's own scale, so the app sends Trakt the same number. **Words up to 700
      characters as a person counts them** (grapheme clusters, as Swift counts), the app's own cap, **in one paragraph**:
      each line break becomes a space, as the app keeps them. Both changed the same day, in 0.10.1 (the maintainer's
      decision, from the app's session): 280 at first, raised to fill the share card at twice its height, about eighteen
      lines; and line breaks became spaces because a blank line takes a card's room without counting against the
      limit. 0.10.0 refuses a rating whose words are over 280 (a 400), the stars with them, hence 0.10.1 the same
      day; and `/Info` says the number (`Reviews.TextCharacters`), as the app's session asked, and the app
      sends a server that does not say it words cut to 280, at a word, keeping the whole note on the device.
    - **The latest rating wins, by when the person made it** (`RatedAt`, by the device's clock), not by when it reaches
      the server: a phone that rated offline at 20:00 does not undo the iPad's rating at 20:05 when it lands. No version
      to name and no 412, unlike `/Store` (idea 1): each review has one author, so there is nothing to merge, and the
      only clash is one person's two devices, where the later act should stand. A device's clock may be ten minutes
      ahead at most. A deletion is timed the same way.
    - **What can be rated**: films, episodes and series as a whole, that the person can see (Jellyfin's own check,
      `GetItemById(id, userId)`). Not seasons (the app rated none then; seasons from 0.13.0, 28), music, books or home
      videos. An item gone from the
      library can still be rated by whoever rated or watched it, from what was kept; anyone else gets the 404 an id
      that never existed gets, so an id tells nobody what another person watched.
    - **What the item was** goes in `media`, as for history, so a review shows its title, show and numbers after the
      item has gone, and the same listener marks it removed. So `media` now holds series as a whole (`kind`
      `Series`), with keys of their own (`tmdb-series:…`) so a series never shares one with a film that has the same
      TMDb number.
    - **Deleting, and §10.2.** §10.2 is about the schema: migrations only add, and 0006 only adds a table. *The plugin
      never deletes history* is about what the plugin does by itself; viewing history is still never deleted. A review
      is the person's own words, and deleting one is their act. The row stays as a marker, so their other devices hear
      of it, but **its rating and words are cleared, not hidden**: someone who deletes what they wrote expects it gone,
      and an admin's export should not keep it. Nightly backups hold it until they are pruned (seven daily, four
      weekly).
    - **Private**: only the person writes their reviews; an admin may read anyone's with `UserId`, as with the rest of
      their data. In the export, standing reviews only: JSON `Reviews` beside the history, and in the CSV a row a
      review after each person's viewings (`kind` `Review`, with `rated_at`, `stars` out of five and `review` at the
      end), so one file still holds everything. An export of everyone includes people with reviews who are not
      recorded.
    - **Trakt: `/Info`'s `You.Trakt`**, `{ "Installed", "Linked" }`, whether Jellyfin's Trakt plugin is running and
      whether the caller has linked their Trakt account to it: the app sends ratings to Trakt through that plugin and
      cannot ask it who is linked (those calls are admin only). **Read in the same process from the Trakt plugin's
      settings as it holds them in memory**: Jellyfin's `IPluginManager` gives the running plugin, its
      `IHasPluginConfiguration.Configuration` the settings, and reflection reads `TraktUsers`, each with
      `LinkedMbUserId` and `AccessToken`, the names from version 26 (10.10) to 33 (12.1), read from its source on
      2026-11-30. **Reflection rather than its XML file**: it is what the Trakt plugin itself is using that moment, it
      needs no file path (which differs by platform), and the names are the same either way, the file being the same
      object written out. *Linked* is the Trakt plugin's own test before it sends a rating
      (`UserHelper.GetTraktUser(…, authorized: true)`): an entry for the person with an access token. The token is
      tested for being there and nothing else: never kept, copied, logged or returned. A Trakt plugin whose settings
      take another shape answers `Linked: null`, with one warning in the log naming what was missing, never a value.
      The reading is in the core library (`TraktSettings`, no Jellyfin types), tested against copies of both versions'
      shapes; only finding the plugin is in the adapter (`TraktLink`). Tried against the real Trakt plugin, version 33,
      installed from Jellyfin's catalog on the local 12.1 server (with the maintainer's go-ahead): installed and not
      linked with no entry, and with an entry for the person but no token (added for the test and taken out again);
      never *don't know*, and nothing in the log. Linked with a real Trakt account is still to be seen.
    - **Not built**: sending ratings to Trakt (the app calls the Trakt plugin itself), reading them from Trakt (still
      open, 17), and sharing reviews within the household (still open, 18).
    - Checked on both test servers with `tools/review-check.py`: on the Docker 10.10.7 server with the admin and the
      ordinary viewer, on the local 12.1 server as `claude`.

### Decided 2026-11-28

23. **Counting installs: downloads, not a check-in from the plugin (§13a).** Asked for by the maintainer: how many
    servers run the plugin, without collecting anything about them. Two ways were weighed.
    - **Counting the zip downloads servers already make**, through a Worker on their way to GitHub. Nothing new leaves
      a server, and the plugin needs no setting. A download is an install or an update, and the two cannot be told
      apart; a release's count a couple of weeks on is roughly the servers running it.
    - **A weekly check-in from each server**, which would also see a server that never updates. But it is something new
      sent off every server unasked (the README promises only the notifications are), it would need its own setting,
      and to be honest about privacy it would be off until an admin turned it on, so it would count only those who did.

    Downloads it is. Measured the same day: Jellyfin's requests name it `Jellyfin-Server/10.10.7` on the Docker
    server and `Jellyfin-Server/12.1.0` on the local one, and a catalog install on 10.10.7 follows the Worker's redirect
    and checks the MD5 as before. Anything the Worker does not recognise is counted as *other*. The Worker's address is
    on `workers.dev` for now; a `jellymold.app` one is a change of one line at any release.

### Decided 2026-11-27

22. **New episodes, for JellyMold's notifications, §16 idea 16**, asked for by the app's session to a contract it
    built the relay to (`../JellyMold/docs/seerr-notifications.md`). While on, `/Info` lists `episodeNotifications`,
    which the app's *Each episode* switch waits for.
    - **On by default**, as the app asked: *Tell JellyMold apps about new episodes*. **It sends something off the server
      without an admin entering anything**, the first feature that does; the settings page and the README say what.
    - **What leaves the server**: only for a show somebody here requested through Seerr and asked to hear about each
      episode of (the relay's list, asked for at most every five minutes), the show's name, its TMDB and TVDB ids and
      Jellyfin id, and each new episode's season, number, title and Jellyfin id (and, from 2026-12-01, each of those
      seasons' length: decision 26). Nothing about the rest of the library, and nothing about who watches what. **The
      relay is not contacted until an episode arrives**: a server where none do never contacts it.
    - **Batched per series**: sent once no new episode of the series has arrived for 90 seconds, or ten minutes after
      its first, so a season added in one scan is one notification. Each episode is **read again from the library when
      its batch goes**, not when it arrived: the scan makes it before its metadata. An episode deleted meanwhile is left
      out. A batch the relay could not be told about is tried again for half an hour after its first episode.
    - **A scan adds an episode before writing its series' id on it** (seen on 10.10.7: the first test found every
      batch empty), so the series is found through the episode's folders (`Episode.Series`).
    - **Held while the series has neither a TMDB nor a TVDB id**: a new series may not have its metadata yet. Ten
      minutes on, it goes if it has one by then, or not at all. (The relay matched on TMDB only at first; the app's
      session made it match on TVDB too, the same day.)
    - **At most 200 episodes a request**, all the relay reads, and well under its 64 KB (raised from 16 KB the same
      day): a bigger batch keeps its earliest 200.
    - **The instance and its secret are kept apart from the settings**, in `data/jellymold/relay.json`, readable by the
      server's account alone: Jellyfin's settings API hands the settings to an admin's browser, which posts them back
      whole. The secret travels only in the `Authorization` header and is in no log, error or answer. A new instance
      on a 401 (the relay was reset), and one retry; remade after a refusal at most every half hour, as the relay keeps
      twenty a server.
    - `NotificationRelay`, not on the settings page, points the plugin at a stand-in relay for testing.

### Decided 2026-11-22

21. **The server's clock, §16 idea 15**, asked for by the app's session. Measured on 10.10.7 the same day: outside an
    account's allowed hours Jellyfin answers every request with a 403 and refuses a sign-in, but a static stream already
    playing carries on, so the app ends the viewing itself and warns before it does; for that it needs the zone the
    schedule is kept in. **An IANA name** (`Europe/London`), which every app platform reads; a Windows server's own name
    is converted, and where there is no IANA name the field is null and `UtcOffsetSeconds` is there. **The zone the
    server runs in, not the household's**: a Docker container left on UTC keeps its schedules in UTC, and reporting that
    is the point. No schedule is read or kept by the plugin; the app reads the account's own from Jellyfin.
---

## Sources

Read from source on 2026-10-30: Jellyfin at tag `v10.10.7`, and each plugin at its 10.10 release.

| Fact | Where |
|---|---|
| Playback events, both forms; event args fields | `MediaBrowser.Controller/Session/ISessionManager.cs`, `MediaBrowser.Controller/Library/PlaybackProgressEventArgs.cs`, `Emby.Server.Implementations/Session/SessionManager.cs` |
| The server's one-second progress timer (`IsAutomated`) | `MediaBrowser.Controller/Session/SessionInfo.cs` (`OnProgressTimerCallback`) |
| Idle stop: every 5 min, over 5 min silent, invented position, no flag | `SessionManager.CheckForIdlePlayback` |
| Session removed without a stop | `SessionManager` (session end path) |
| No playback speed field | `MediaBrowser.Model/Session/PlaybackProgressInfo.cs`, `PlayerStateInfo.cs` |
| Watched rule (`MinResumePct` 5, `MaxResumePct` 90, `MinResumeDurationSeconds` 300); start clears the tick and bumps the play count | `Emby.Server.Implementations/Library/UserDataManager.cs`, `MediaBrowser.Model/Configuration/ServerConfiguration.cs` |
| Save reasons (`TogglePlayed`, `PlaybackFinished`…) | `MediaBrowser.Model/Entities/UserDataSaveReason.cs` |
| Watch data survives item and user deletion; keys; read by key | `Emby.Server.Implementations/Data/SqliteUserDataRepository.cs`, `SqliteItemRepository.DeleteItem`, `MediaBrowser.Controller/Persistence/IUserDataRepository.cs` |
| One removal event per deleted series | `LibraryManager.DeleteItem` |
| User deleted (consumer form) | `Jellyfin.Server.Implementations/Users/UserManager.cs` |
| Policies and claims | `MediaBrowser.Common/Api/Policies.cs`, `Jellyfin.Api/Auth/CustomAuthenticationHandler.cs` |
| Media segment providers, the 12-hour task, skip-if-present | `MediaBrowser.Controller/MediaSegements/IMediaSegmentProvider.cs`, `MediaSegmentManager`, `MediaSegmentExtractionTask` |
| ffmpeg's path for a plugin, on both 10.10.7 and 12.1 | `MediaBrowser.Controller/MediaEncoding/IMediaEncoder.cs` (`EncoderPath`) |
| `cropdetect`'s report: first and last non-black row and column, crossed for a black frame | Run on 2026-11-07 with jellyfin-ffmpeg 8.1.2 (Jellyfin 12.1 on the Mac) and the one in the Jellyfin 10.10.7 image |
| Subtitle extraction: all tracks in one pass, on first request, kept in `data/subtitles` | `MediaBrowser.MediaEncoding/Subtitles/SubtitleEncoder.cs` |
| Quick Connect: six digits, ten minutes | `Emby.Server.Implementations/QuickConnect/QuickConnectManager.cs` |
| SQLite versions (`Microsoft.Data.Sqlite` 8.0.11, SQLitePCLRaw 2.1.6) | `Directory.Packages.props` |
| Packages' licence GPL-3.0-only | `MediaBrowser.Controller.csproj`, `MediaBrowser.Model.csproj` |
| Playback Reporting schema, local-time dates, 20 s rule, 3-month trim, admin-only API | `jellyfin-plugin-playbackreporting` v16: `Data/ActivityRepository.cs`, `EventMonitorEntryPoint.cs`, `TaskCleanDb.cs` |
| The relay's three calls, its 16 KB limit, twenty instances a server, a show found by its TMDB id | `../JellyMold/services/push-relay/src/index.ts` and `docs/seerr-notifications.md`, read 2026-11-27 |
| A new episode's series id unset when `ItemAdded` is raised during a scan | Seen on the Docker 10.10.7 server, 2026-11-27 |
| Jellyfin's TMDb client: a singleton; `GetSeriesAsync(int, string?, string?, [string? countryCode,] CancellationToken)`, cached an hour by id and language; the server's TMDB key or Jellyfin's own (10.10.7 and 12.1) | `MediaBrowser.Providers/Plugins/Tmdb/TmdbClientManager.cs`, `Emby.Server.Implementations/ApplicationHost.cs`, read 2026-12-01 |
| A TV show's seasons, each `SeasonNumber` and `EpisodeCount` (TMDbLib 2.2.0 for 10.10.7, 3.0.0 for 12.1) | `TMDbLib/Objects/TvShows/TvShow.cs`, `TMDbLib/Objects/Search/SearchTvSeason.cs`, read 2026-12-01 |
| Jellyfin makes no missing-episode placeholders itself, only removes them; `Season.GetEpisodes()` includes them | `MediaBrowser.Providers/TV/SeriesMetadataService.cs`, `MediaBrowser.Controller/Entities/TV/Season.cs`, 10.10.7 and 12.1, read 2026-12-01 |
| An update waits for a restart; Jellyfin's own restart loads it; Playback Reporting 16 stops that restart on 10.10.7 | Tested 2026-11-19 on the Docker 10.10.7 server, with each plugin in and out; forum reports of the same error |
| The Trakt plugin's settings (`TraktUsers`, each `LinkedMbUserId` and `AccessToken`); linked meaning an entry with an access token; its rate call open to any signed-in person, its link and status calls admin only; its id; version 26 for 10.10, 33 for 12.1 | `jellyfin-plugin-trakt` v26 and v33: `Configuration/PluginConfiguration.cs`, `Model/TraktUser.cs`, `Helpers/UserHelper.cs`, `Api/TraktController.cs`, `build.yaml`, read 2026-11-30 |
| Trakt's terms: an app's credentials not to be shared with other services, each app its own client id, paid apps allowed, the Community Apps limit; refresh tokens single-use | developer.trakt.tv: `api-use-policy` (updated 2026-10-20), `create-an-app`, `authentication-oauth`, `rate-limiting`, read 2026-11-30 |
| An item looked up for a person, with their access checked | `MediaBrowser.Controller/Library/ILibraryManager.cs` (`GetItemById<T>(Guid, Guid)`), 10.10.7 and 12.1 |
| Template layout; manifest format and MD5 check | `jellyfin-plugin-template` (2024 layout), `MediaBrowser.Model/Updates/*`, `InstallationManager.cs` |
| Jellyfin's requests naming it `Jellyfin-Server/<version>`; a catalog install following a redirect | Seen on the Docker 10.10.7 server and (the name) the local 12.1 server, 2026-11-28 |
| Analytics Engine: 100,000 data points a day free, kept for three months | developers.cloudflare.com/analytics/analytics-engine, pricing and limits, read 2026-11-28 |
| Chapter Segments Provider patterns | `jellyfin-plugin-chapter-segments` v1.0.0, `Configuration/PluginConfiguration.cs` |
| A sign-in's device renamed by a request naming another `Device` or `Version` | `Jellyfin.Server.Implementations/Security/AuthorizationContext.cs` |
| HLS master: subtitle playlists asked for in 30-second pieces, with the caller's token; the caller's address deciding the extra variants (read 2026-11-19, 10.10.7 and 12.1) | `Jellyfin.Api/Helpers/DynamicHlsHelper.cs` (`AddSubtitles`, `EnableAdaptiveBitrateStreaming`) |
| Subtitle playlist signed in, the item visible to the caller; pieces with no sign-in, every one opening `MPEGTS:900000` (the same) | `Jellyfin.Api/Controllers/SubtitleController.cs` |
| A token in the address: `ApiKey`, and `api_key` (on 12 only with legacy authorization) (the same) | `Jellyfin.Server.Implementations/Security/AuthorizationContext.cs`, `MediaBrowser.Model/Dlna/StreamInfo.cs` |
| fMP4 video starts at zero, so its subtitles need `MPEGTS:0`; Jellyfin's fix sets it by segment container | jellyfin/jellyfin PR #17299 (merged 2026-10-13; in no release on 2026-11-19); measured in the CarPlay Simulator by the app's session, `../JellyMold/docs/carplay.md` |
| A video job restarted for a piece over 24 seconds' worth of pieces past the newest, or before it, beginning at that piece; one job per play session, its files `{name}.m3u8`, `{name}-1.mp4`, `{name}{n}.mp4` (10.10.7 and 12.1) | `Jellyfin.Api/Controllers/DynamicHlsController.cs` (`GetDynamicSegment`, `GetSegmentPath`), `MediaBrowser.MediaEncoding/Transcoding/TranscodeManager.cs` |
| fMP4 seeking with `-noaccurate_seek`, so a job begins at the keyframe before; 12.1 adding `movflags=+frag_discont`, 10.10.7 not | `MediaBrowser.Controller/MediaEncoding/EncodingHelper.cs` (`GetFastSeekCommandLineParameter`), `DynamicHlsController.GetCommandLineArguments`; measured on both test servers 2026-11-19: a 10.10.7 job begun mid-film writes its pieces from zero and its start as an empty edit, a 12.1 one the film's time |
