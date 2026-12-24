# Library cache — specification (`CACHE`)

Status: **done**, merged to `main`. Requirements are in `docs/SPEC.md` §24; this file keeps the design and the
invalidation matrix.

## 1. Goal

The library pages (Sonarr shows/seasons, Radarr movies, Lidarr artists/albums) wait for the *arr on every visit; a big
Radarr `movie` list or a Lidarr artist's track files can take seconds. Keep the *arr's answers in the SQLite database so a
page paints at once from the last known data, then quietly brings itself up to date.

Two rules decide every design choice below:

1. **Never show data older than the user's own last action.** After a delete, add, toggle, grab, encode or restore made
   through RnHuntarr, the next read of anything that action touched goes to the *arr, not the cache.
2. **The cache only holds what the *arr said.** Everything RnHuntarr knows itself (encoded copies on disk, encode jobs,
   favourites, likes, path mappings, the encoding format) is laid over the cached data on every read, exactly as today.
   Encoding, favourites and settings changes therefore never invalidate the cache.

## 2. Out of scope

- Interactive release search (`…/releases`), grabs, the *arr queue, *arr logs, system status, the hunt engine's own
  reads (missing/cutoff paging, queue size): these must be live.
- The Upgrades/Missing lists (`/api/instances/{id}/upgrades|missing`) and `/api/library-stats`: hunt-facing and cheap;
  leave live. (Can be revisited later.)
- File streams and downloads (audio stream, album zip, video download).
- Cover art: already cached by the browser for a day (`Cached` in `LibraryEndpoints`). Not moved to disk.
- *arr webhooks / SignalR push: a possible later phase (§8); not needed for correctness here.
- SABnzbd, Prowlarr, Profilarr: not *arr library data.

## 3. Requirements

| ID | Requirement |
|----|-------------|
| CACHE-01 | The cached library reads (§5) answer from the database when an entry exists, without waiting for the *arr. |
| CACHE-02 | An entry older than the **fresh window** (60 s) is served and then refreshed: the response says it is stale, and the UI asks again with `?refresh=true`, which goes to the *arr, stores the answer and returns it. |
| CACHE-03 | `?refresh=true` on any cached read always asks the *arr; concurrent refreshes of the same entry share one *arr call (single flight). |
| CACHE-04 | Every RnHuntarr action that changes *arr data invalidates the entries it touches (§6) before it answers, so the follow-up read is live (rule 1). |
| CACHE-05 | Changes made outside RnHuntarr (imports, deletes, renames in the *arr itself) are picked up by a history watcher (§7) that invalidates the affected entries within about a minute. Anything history does not record is bounded by CACHE-02. |
| CACHE-06 | If the *arr cannot be reached and an entry exists, the entry is served with its age and the error; the page shows a notice ("Radarr is unreachable — showing data from 2 h ago"). Without an entry the read fails as today (502). |
| CACHE-07 | Encoded/encoding state, favourites, likes, `InFormat`, local paths and links are computed per request from the cached *arr data plus RnHuntarr's own state; none of it is stored in the cache. |
| CACHE-08 | Editing an instance's URL or API key, deleting the instance, or a new RnHuntarr version with a changed cache shape drops that instance's (or every) entry. |
| CACHE-09 | Settings → General has **Clear library cache**, and each library page has a refresh button that reloads with `?refresh=true`. |
| CACHE-10 | Entries not read for 30 days are deleted by the daily pruner. |
| CACHE-11 | The cache never holds API keys or other secrets; only the trimmed records RnHuntarr already deserialises (§4). |
| CACHE-12 | Global search (LIB-26) rebuilds an instance's index after any invalidation of that instance's lists, so new or deleted items show up at the next search instead of after 10 minutes. Until it is rebuilt the last index answers, without the items the invalidation names (`movie/42`), which keeps rule 1 (LIB-70). |
| CACHE-13 | A whole-library list (`series`, `movies`, `artists`, `albums`) invalidated by a few known shows, movies or artists is patched: those are read again and put in the stored list, which keeps its age. Rule 1 holds, as what changed is read live. |
| CACHE-14 | Reads that take a call per artist or show skip, on the UI's second ask, those whose file count and size are as when last read (kept as `trackfiles/stats` and `episodes/stats`), for at most a day. |
| CACHE-15 | A background job loads the whole-library lists and Lidarr's track files ahead. |
| CACHE-16 | Answers waiting to be stored are written together, up to 25 in one transaction. One invalidated while it waits or is written isn't served (rule 1). |

## 4. Design

### Storage

One table, `ArrCacheEntries`:

| Column | Type | Notes |
|--------|------|-------|
| `InstanceId` | Guid | PK part 1 |
| `Key` | text | PK part 2, e.g. `movies`, `movie/42`, `episodes/7` (§5) |
| `Json` | text | The **trimmed** records (`RadarrMovieIn`, `SonarrEpisode`…) re-serialised, not the *arr's raw payload: a few KB per item instead of Radarr's full movie JSON |
| `Shape` | int | `ArrCache.Shape` constant; bump it whenever a cached record type changes, so old rows read as misses |
| `FetchedAt` | DateTime (UTC) | When the *arr answered (DateTime, as elsewhere: SQLite can't compare DateTimeOffset) |
| `Invalid` | bool | Set by invalidation; an invalid entry is never served (rule 1) — the read goes live |
| `ReadAt` | DateTime (UTC) | For CACHE-10; written at most once a day |

Invalidation sets `Invalid` rather than deleting, so CACHE-06 can still serve it when the *arr is down **and** say so.
(Serving an invalid entry is only allowed in that error path, flagged.)

### Service

`ArrCache` (singleton, `TimeProvider`-driven, tests with a fake clock):

```csharp
Task<CacheResult<T>> Get<T>(Instance i, string key, bool refresh, Func<CancellationToken, Task<T>> fetch, CancellationToken ct);
Task Invalidate(Guid instanceId, params string[] keys);      // exact keys
Task InvalidatePrefix(Guid instanceId, string prefix);       // e.g. "episodes/"
Task Drop(Guid? instanceId);                                 // CACHE-08/09: delete rows (all when null)
```

`CacheResult<T>(T Value, CacheState State, DateTimeOffset FetchedAt, string? Error)` with `State` = `Live | Fresh | Stale | Offline`.

- Miss, `Invalid`, or `refresh=true` → fetch live (single flight per `(instance,key)`, like `SearchIndex`'s task
  dictionary; the shared fetch is not cancelled by one request's token), store, return `Live`.
- Hit within 60 s → `Fresh`. Older → `Stale` (no server-side background fetch: the UI's `?refresh=true` does it, so there
  is one code path and no work for pages nobody is looking at).
- Live fetch fails and an entry exists → `Offline` with `ArrErrors.Describe(e)`.

`LibraryEndpoints.With` gains the cache: endpoints pass a key and a fetch delegate for the *arr part only, then apply
the overlay (CACHE-07) to whatever came back.

### HTTP

Cached reads add headers, so response bodies don't change shape:

- `X-Cache: live | fresh | stale | offline`
- `X-Cache-Age: <seconds>`
- `X-Cache-Error: <message>` (offline only)

### UI

`ui/src/lib/api.ts` gets `getCached<T>(url, apply)`: GET, `apply(data, meta)`; if `stale`, GET `url?refresh=true` and
`apply` again. Pages switch their `get<…>()` calls for the cached endpoints to it. A small shared component shows
`offline` notices and the refresh button (CACHE-09). After any action the page already reloads; because the action
invalidated the entry, that reload is live.

Watch for: a stale paint followed by a live one must not reset scroll, filters, open dialogs or the player; apply data
into existing `$state` rather than re-mounting.

## 5. Cached reads and their keys

| Endpoint | Key(s) | *arr calls behind it | Overlay applied per request |
|----------|--------|----------------------|----------------------------|
| `GET series` | `series` | `series` | — |
| `GET series/{s}` | `series/{s}` | `series/{s}` | `Link` |
| `GET series/{s}/episodes` | `episodes/{s}` | `episode?seriesId`, `episodefile?seriesId` | `Encoded` (disk), `Encoding` (jobs) |
| `GET encoded-episodes` | `series`, `episodes/{s}` per show with copies | `series`, `episode?seriesId`, `episodefile?seriesId` × N | which files have a copy, its name and size (folder scan) |
| `GET movies` | `movies` | `movie` | `Encoded` (folder scan), `Favorite` |
| `GET movies/{m}` | `movie/{m}` | `movie/{m}` | `Encoded`, `Encoding`, `Favorite`, `Files` (encoded row + ffprobe, see §8 note), `Link` |
| `GET artists` | `artists` | `artist` | — |
| `GET artists/formats` | `trackfiles/artist/{a}` per artist + `artists` | `artist`, `trackfile?artistId` × N | `InFormat` from the current encoding format |
| `GET artists/{a}` | `artist/{a}` | `artist/{a}` | `Link` |
| `GET artists/{a}/albums` | `albums/{a}`, `trackfiles/artist/{a}` | `album?artistId`, `trackfile?artistId` | `Qualities`, `InFormat`, `Link` |
| `GET albums/{b}/tracks` | `tracks/{b}` (tracks and track files together) | `track?albumId`, `trackfile?albumId` | size/bitrate/quality join |
| `GET artists/{a}/tracks` | `tracks/artist/{a}` | `track?artistId` | — |
| `GET calendar` | `calendar/{start}/{end}` | `calendar?…` | — (pruned after 2 days unread; month grids repeat) |
| `GET collections` (LIB-69) | `collections` (with the exclusions, profiles and folders), `movies` | `collection`, `exclusions`, `qualityprofile`, `rootfolder`, `movie` | which movies are in the library |
| `GET discover`, `artist-discover`, `series-discover` | `discover` | *arr lists + TMDB/ListenBrainz | — ; fresh window **1 h** for these (replaces the two `shortcut:` comments about rate limits) |

Not cached: `shuffle` (may later read `artists` + `tracks/artist/{a}` from the cache), `likes/tracks` and saved queues
(`TrackLookup`; fine to leave live), and everything in §2.

Keys that store two *arr calls store both results in one row (one JSON object), so they are fetched and invalidated
together.

## 6. Invalidation matrix (audit of every write)

`I` = invalidate exact key; `P` = invalidate prefix; `S` = rebuild search index (CACHE-12). Where the endpoint lacks an id it
needs (e.g. episode → series), it reads it from the *arr response it already fetches or from the cached `episodes/*`
rows; never guess.

### Through RnHuntarr — `LibraryEndpoints`

| Action (endpoint) | Invalidates |
|-------------------|-------------|
| Series monitored `PUT series/{s}/monitored` | `series/{s}`, `series` |
| Season monitored `PUT series/{s}/seasons/{n}/monitored` | `series/{s}`, `series`, `episodes/{s}` (Sonarr cascades to episodes) |
| Episode monitored `PUT episodes/{e}/monitored` | `episodes/{s}`, `series/{s}`, `series`, `calendar/*` (series from `GET episode/{e}`; if Sonarr can't answer, every `series*`, `episodes/*` and `calendar/*`) |
| Delete episode file `DELETE episodes/{e}/file` | `episodes/{s}`, `series/{s}`, `series`, `calendar/*` (P) |
| Delete series `DELETE series/{s}` | `series`, `series/{s}`, `episodes/{s}`, `calendar/*`, `discover`, S |
| Episode search `POST episodes/{e}/search` | nothing (no library change until import → §7) |
| Movie monitored `PUT movies/{m}/monitored` | `movie/{m}`, `movies` |
| Delete movie file `DELETE movies/{m}/file` | `movie/{m}`, `movies`, `calendar/*` |
| Delete movie `DELETE movies/{m}` | `movies`, `movie/{m}`, `calendar/*`, `discover`, `collections`, S |
| Collection monitored `PUT collections/{c}/monitored` | `collections` |
| Movie search `POST movies/{m}/search` | nothing |
| Artist monitored `PUT artists/{a}/monitored` | `artist/{a}`, `artists`, `albums/{a}`, `calendar/*` |
| Artist quality profile `PUT artists/{a}/quality-profile` | `artist/{a}`, `artists`, `albums/{a}`, `calendar/*` |
| Several at once `PUT series/edit`, `PUT movies/edit`, `PUT artists/edit` (LIB-68) | as each one's monitored or quality profile change |
| Album monitored `PUT albums/{b}/monitored` | `albums/{a}` (artist from the album the PUT already reads), `artist/{a}`, `artists`, `calendar/*` |
| Delete album files `DELETE albums/{b}/files` | `tracks/{b}`, `trackfiles/artist/{a}`, `albums/{a}`, `artist/{a}`, `artists`, `tracks/artist/{a}`, `calendar/*` |
| Album search `POST albums/{b}/search` | nothing |
| Grab release `POST releases` | nothing (queue only; import → §7) |
| Manual import `POST manual-import` (HOME-13) | what an import of that show (with its episodes), movie or artist (with its files) changes |
| Discover or Search add (movie / show / artist) | `movies` / `series` / `artists`, `discover`, `calendar/*`, S; for a movie `collections` too |
| Discover ignore and its Undo (movie / show / artist) | `discover`; for a movie `collections` too |

### Through RnHuntarr — elsewhere

| Action | Invalidates |
|--------|-------------|
| Upgrades/Missing **ignore** (`UpgradeEndpoints` → strategy `Ignore`: unmonitors episode / movie / album) | Sonarr: `episodes/{s}` (look up the episode's series), `series/{s}`; Radarr: `movie/{m}`, `movies`; Lidarr: `albums/{a}`, `artist/{a}`, `artists`, `tracks/{b}`, `calendar/*` (look up the album's artist; every artist's entries if Lidarr can't say) |
| Upgrades/Missing **search** (`ArrWanted` → library search endpoints) | nothing |
| Hunt engine searches (`HuntContext.PostCommand`) | nothing |
| Import (`POST instances/{id}/import`) | nothing directly; §7 sees the imports |
| **Audio encode finished** (`Encoder` → `Rescan` / `FlushRescans`: `RescanFolders`) | After the command **completes** (wait with `WaitForCommand` in the background, then): `tracks/{b}`, `trackfiles/artist/{a}`, `tracks/artist/{a}`, `albums/{a}`, `artist/{a}`, `artists`, `calendar/*`. Files change extension, size and quality; until Lidarr has rescanned, the old cache is the truth Lidarr would give anyway. Album ids come from the jobs (`AlbumId`); the artist from a `GET album/{b}`. |
| **Audio restore** (`POST albums/{b}/restore`, `POST encoding/jobs/{j}/restore`) | Same as audio encode finished. |
| Audio encode queued / cancelled / held, video encode anything, delete encoded video copy, leftovers delete | nothing: overlay only (CACHE-07) |
| Favourite / like / saved queue | nothing: overlay only |
| Instance edit `PUT instances/{id}` | if `api_url` or `api_key` changed: `Drop(id)`, S. Other fields: nothing. Use `SettingsChanged`, but compare old/new so a pause toggle doesn't wipe the cache. |
| Instance delete `DELETE instances/{id}` | `Drop(id)`, S |
| General settings (path maps, encoding format, TMDB key) | nothing for library keys (overlay); TMDB key change → `discover` of every Sonarr instance |

### Outside RnHuntarr — §7 history watcher

| *arr history event | Invalidates |
|--------------------|-------------|
| Sonarr `downloadFolderImported`, `seriesFolderImported`, `episodeFileDeleted`, `episodeFileRenamed` | `episodes/{s}`, `series/{s}`, `series`, `calendar/*` |
| Sonarr `grabbed`, `downloadFailed`, `downloadIgnored` | nothing (queue only) |
| Radarr `downloadFolderImported`, `movieFolderImported`, `movieFileDeleted`, `movieFileRenamed` | `movie/{m}`, `movies`, `calendar/*` |
| Lidarr `trackFileImported`, `trackFileDeleted`, `trackFileRenamed`, `trackFileRetagged`, `albumImportIncomplete`, `downloadImported` | `tracks/{b}`, `trackfiles/artist/{a}`, `albums/{a}`, `artist/{a}`, `artists`, `tracks/artist/{a}`, `calendar/*` |
| Any event naming an id the cache has never seen (a new series/movie/artist added in the *arr) | the list key (`series` / `movies` / `artists`), S |

Not in history, so bounded only by CACHE-02 (one visit): monitored toggles, quality-profile or tag edits, metadata
refreshes (new episodes announced, titles changed), and items added and removed without any file event. Document this
in the UI help text for the refresh button.

## 7. History watcher

Generalise `EncodeWatcher`'s history polling rather than adding a second poller hitting the same endpoint:

- One `HistoryWatcher` (every minute, per live Sonarr/Radarr/Lidarr instance with a URL and key, **whether or not
  auto-encode is on**) reads `history/since?date=…` with **all** event types, keeps its own `since` per instance, and
  publishes the events.
- The cache invalidates from them (§6); `EncodeWatcher` keeps its current behaviour by filtering the same events
  (`trackFileImported` / `downloadFolderImported`) only while auto-encode is on, and keeps its "start from now when turned
  on" semantics (ENC-06, VENC-12) — it must not suddenly queue old imports because the watcher started earlier.
- First run after start: `since` = the oldest `FetchedAt` of that instance's entries (so changes made while RnHuntarr
  was down are caught), capped at 24 h; older than that → invalidate the instance's list keys instead.
- A failed poll keeps `since` unchanged and logs once per outage, not every minute.

## 8. Notes and risks

- **Concurrency.** The single-flight dictionary is in memory; two RnHuntarr processes on one database are not supported
  anyway. Writes go through a short-lived `HuntarrDb` scope; never hold one across the *arr call.
- **Size.** A 5 000-movie Radarr trimmed to `RadarrMovieIn` is a few MB of JSON in one row. Fine for SQLite; if it
  isn't, split `movies` per page later (`shortcut:` comment).
- **Race: action vs. refresh in flight.** If a live fetch started before an invalidation finishes after it, it must not
  store its now-old answer as valid: stamp each entry with an invalidation generation and discard a write whose
  generation is behind.
- **ffprobe on the movie page** (`Ffmpeg.VideoInfo` for the encoded row) still runs per view. Memoise it in memory by
  `(path, size, mtime)`; that is local-file data, not *arr data, so it stays out of `ArrCacheEntries`.
- **`EncodedCopies` folder scan** on `GET movies` also runs per view; leave it unless measurement says otherwise.
- **Migrations.** Add an EF migration for the table (see `Data/Migrations`); no data to migrate.
- **Upgrades.** Bump `ArrCache.Shape` whenever a cached record (`SonarrSeries`, `RadarrMovieIn`, …) gains or changes a
  field, or old entries will deserialise with the new field missing. Add a test that fails when a cached record's shape
  changes without a bump (e.g. a hash of the record types' property lists).
- **C1 decisions.** Table `arr_cache`, entity `ArrCacheEntry`, service `Arr/ArrCache.cs` (registered, not yet used).
  Offline (CACHE-06) applies to timeouts, connection failures and 5xx only; a 4xx (the item is gone) is rethrown, so a
  deleted movie is never served from the cache. Invalidation sequence numbers live in memory (the `Invalid` column
  persists across restarts, so nothing is lost). A refresh never joins a fetch that has already finished. Per-key
  fresh window override (`freshFor`) exists for discover's 1 h. The shape-change guard test (below) is for C2, once
  the cached record types are chosen.
- **C2 decisions.** `CacheResult.Describe` writes the headers; `X-Cache-Error` is URI-escaped (header values must be
  ASCII) and the UI decodes it. Every write invalidates in a `finally`, so an action whose answer was lost on the way
  back still invalidates. `LibraryEndpoints.MovieChanged` is the one Radarr invalidation helper (also used by the
  Upgrades/Missing ignore); `SetMonitored` takes a `changed` callback, which C3/C4 reuse for series, seasons, artists
  and albums. UI: `getCached` in `lib/api.ts`, the `Cached` class in `lib/cache.svelte.ts`, `CacheNotice.svelte`, and a
  `reload` prop on `LibraryHead` for the reload button. The shape guard is `RadarrCacheTests.Cached_shapes_change_only_with_a_shape_bump`:
  add each phase's cached types to its list (that changes the hash: bump `Shape` then, since nothing is released yet
  it costs nothing). Checked in the browser against a fake Radarr: fresh → stale → one `?refresh=true`, the reload
  button, and the offline notice on both pages.
- **C3 decisions.** `episodes/{s}` caches Sonarr's episodes and episode files together (`SonarrEpisodesIn`).
  `SonarrEpisode` gained `SeriesId` (Sonarr sends it) so the file delete knows the show. `SeriesChanged` and
  `EpisodeChanged` in `LibraryEndpoints` are the Sonarr helpers; anything touching episodes also invalidates
  `calendar/*` and the `series` list, since the calendar shows monitored flags and the list counts files. When Sonarr
  can't say which show an episode belongs to, every show's entries go (safe, and rare). The shape guard moved to
  `ArrCacheTests` and now covers Radarr and Sonarr types (`Shape` = 2). The season page reads two cached entries; the
  notice shows whichever is offline. Full-suite runs showed two timing flakes in `VideoEncodingTests` and
  `EngineTests` (unrelated; pass alone and on rerun).
- **C4 decisions.** `tracks/{b}` caches an album's tracks and track files together (`LidarrTracksIn`), replacing the
  separate `trackfiles/album/{b}` key. `trackfiles/artist/{a}` is shared by the albums page and `artists/formats`.
  Endpoints built from several entries describe the least current one (`ArrCache.Describe(response, …)`: offline,
  stale, fresh, live; the oldest age), so a stale part makes the UI ask again. `SetMonitored`'s `changed` callback now
  gets the item the PUT sent, so the album monitored flip knows its artist. `ArtistChanged` and `AlbumChanged` are the
  Lidarr helpers; when Lidarr can't say whose album it is, every artist's entries go. `Encoder.Rescan` takes the album
  id and, in the background, waits for `RescanFolders` (`WaitForCommand`, 1 s × 600) before invalidating, so the
  encode lane never waits on Lidarr. A test that changed Lidarr's data behind RnHuntarr's back now reads with
  `?refresh=true`. `Shape` = 3. Checked in the browser against a fake Lidarr: the three pages, a monitored flip turning
  the next reads live, and the offline notice after reload.
- **C5 decisions.** `Arr/HistoryWatcher` is the one hosted poller; `EncodeWatcher` is now a plain singleton it hands
  each instance's events to (`Handle`), filtering `trackFileImported` / `downloadFolderImported` client-side and keeping
  its own per-instance start time, so auto-encode still starts from when it was turned on: when the history reaches
  further back (the cache catching up after a restart), events older than that start are skipped. A look advances
  `since` only when both the invalidation and the encode queueing worked. With no cached entries the first look starts
  from now; with entries older than 24 h every entry of the instance is invalidated instead. Events without an id
  (rare) invalidate every entry of that kind. CACHE-12 lives in `ArrCache`: invalidating `movies` / `series` /
  `artists` (exactly, or by a prefix covering them) or dropping an instance drops `SearchIndex`'s snapshot, so the
  10-minute `shortcut:` comment there is gone. CACHE-08: instance `PUT` drops the entries only when the URL or key
  changed; `DELETE` always. Tests that move a fake clock stop the watcher's loop first, since moving the clock wakes it.
- **C6 decisions.** Calendar ranges are cached per exact range (`calendar/{start}/{end}`, UTC); Discover (Radarr,
  Sonarr, Lidarr) is one `discover` entry per instance with a 1 h fresh window (`LibraryEndpoints.DiscoverFor`), which
  replaces the two rate-limit `shortcut:` comments. When TMDB or ListenBrainz fail for every seed, nothing is cached and
  the 502 stays. Sonarr Discover without a TMDB key isn't cached, so saving a key shows the list at once; a changed key
  needs no invalidation (the same recommendations). The calendar pages and Discover use `getLatest` in `lib/api.ts`
  (the cached answer, or the *arr's when that was stale: one paint, no notice) since their loaders return once.
  `DELETE /api/library-cache` is Clear library cache. `ArrCache.Prune` runs in `DailyPruner`: 30 days unread, calendar
  ranges 2 days (not 1, since `ReadAt` is written at most daily), and every entry of another shape. ffprobe for the
  encoded copy is memoised in `Ffmpeg` by path, size and modified time (failures aren't). `Shape` = 4. **Not done:** the
  manual end-to-end check against real Sonarr/Radarr/Lidarr; only fakes were used (browser checks in C2–C4, C6).
- **LIB-70 decisions.** `Invalidate` tells `SearchIndex` after its database write, not before: a search in between would
  have rebuilt from the old rows and kept them for 10 minutes. `Invalidate` hands over the item ids in its keys
  (`SearchIndex.Refresh`); a prefix covering a list names none, so it drops the snapshot (`SearchIndex.Drop`). Index
  builds run on their own thread, since SQLite's async reads block the caller.
- **Later (not this branch):** *arr webhooks (Connect → Webhook) for instant external invalidation; caching
  `library-stats`; disk cache for covers.

## 9. Delivery

Delivered in six phases (C1 service, C2 Radarr, C3 Sonarr, C4 Lidarr, C5 history watcher, C6 calendar, Discover and
upkeep) on `feature/arr-cache`, merged to `main`; each phase's decisions are in §8. Still open: a manual end-to-end check
against real Sonarr, Radarr and Lidarr.

### Test plan (minimum)

- `ArrCache`: miss → live; fresh; stale; refresh; invalid never served except offline; offline with/without entry;
  single flight (two callers, one fetch); generation race (invalidate during fetch → write discarded); shape mismatch
  = miss; prune.
- One test per row of §6's tables that has an effect: perform the action against a fake *arr handler and assert the
  listed keys are invalid and nothing else is.
- History watcher: event → keys; unknown id → list key; failed poll keeps `since`; EncodeWatcher still ignores imports
  before auto-encode was turned on.
- UI: a stale response triggers exactly one `?refresh=true`; an offline response shows the notice.
