# RnHuntarr — Product Specification & Requirements

**Status:** Draft v5 (decisions applied, see §19) · **Date:** 2026-12-09
**Source analysed:** [elfhosted/newtarr](https://github.com/elfhosted/newtarr) @ `adfd605` (a fork of Huntarr v6.6.3, Python/Flask, ~37k lines incl. UI)

This document describes *what* the replacement must do. It captures every user-facing feature of the reference
implementation, the exact algorithms behind the "hunt", the configuration surface, the HTTP API, and the
on-disk data — plus a list of upstream defects we must **not** copy (§15) and security requirements (§14.1).

Requirement keywords: **MUST** = needed for parity, **SHOULD** = strongly recommended, **MAY** = optional.
IDs (e.g. `HUNT-04`) are stable so issues/PRs can reference them.

---

## 1. Purpose

Huntarr is a companion service for the *arr stack. Sonarr/Radarr/etc. only search for an item when it is first
added or when an RSS feed announces it; anything that was missed (old episodes, items added before an indexer
existed, releases below the quality cutoff) stays "wanted" forever. Huntarr **back-fills** libraries by
periodically, slowly and randomly asking each *arr instance to search for a few *missing* items and a few
*cutoff-unmet* (upgradeable) items, while staying gentle on indexers via per-cycle limits, hourly caps and
queue-size limits. (Swaparr, the stalled-download remover, was removed: D-29.)

It does **not** download anything itself, talk to indexers directly, or manage requests. It only calls the
*arr apps' own REST APIs.

## 2. Scope

### 2.1 In scope (parity with newtarr / Huntarr 6.6.3, minus Whisparr)

| Area | Summary |
|---|---|
| Supported apps | Sonarr (v3 API), Radarr (v3), Lidarr (v1). Readarr (v1) dropped from v1 (D-20) |
| Multi-instance | Up to 9 instances per app, each with its **own** connection and search settings (D-5) |
| Hunt engine | One independent loop per instance; missing + upgrade hunts each cycle |
| Search strategies | Sonarr: episodes / season packs / shows; Lidarr: artist / album; Radarr release-date type |
| Rate limiting | Items-per-cycle, sleep between cycles, hourly cap per instance (counts search commands), max download-queue size, command wait/poll |
| De-duplication | Remember each searched item per instance; it becomes eligible again N hours after its last search (D-4); manual reset |
| Scheduler | Time/day-of-week actions: pause/resume hunting, override hourly cap — globally, per app or per instance |
| History | Per-instance log of every item searched, searchable + paginated |
| Statistics | Lifetime "Searches Triggered"/"Upgrades Triggered" per instance (rolled up per app); live hourly API usage |
| Logs | Per-app log files, live streaming to the UI with filter/search |
| Manual controls | "Reset cycle" (run now), reset stats, reset state, clear history, test connection |
| Auth | Single local user, optional TOTP 2FA, three auth modes (login / local-network bypass / no login for SSO proxy) |
| UI | Single-page web UI: Home dashboard, Apps (settings per app), History, Logs, Scheduling, Settings, User |
| Deployment | Single Docker container, port 9705, all state in `/config` |
| Download clients | SABnzbd (§21): queue and download status, pause/resume the queue or one item; up to 9 instances |

### 2.2 Out of scope (explicitly dropped)

- **Whisparr v2 and Whisparr v3 ("Eros")** — deferred (D-2). Their reference behaviour is kept in §6.3 marked *Deferred* so they can be added later.
- **Importing an existing newtarr/Huntarr config** — not needed (D-7); fresh config only.
- Huntarr 7.x+ features: Requestarr, Prowlarr management, Plex OAuth, multi-user/roles, torrent clients and other NZB clients (SABnzbd is in, §21), built-in libraries.
- Telemetry, update checks, phone-home, sponsor/community promo panels, the "Cleanuperr" advert page.
- Windows service install/management (`--install-service` etc.) and PyInstaller bundling — **MAY** be added later.
- Container timezone switching (disabled upstream: `/api/settings/apply-timezone` returns "disabled").
- Stub endpoints `/api/hunt/start` and `/api/hunt/stop` (no-ops upstream).

---

## 3. Glossary

| Term | Meaning |
|---|---|
| **App / app type** | One of `sonarr`, `radarr`, `lidarr` (dropped: `readarr`, D-20; deferred: `whisparr`, `eros`). Plus the pseudo-app `general`. |
| **Instance** | One configured server of an app type (name, URL, API key, enabled). |
| **Cycle** | One pass of an instance's loop (the hunt), followed by a sleep. |
| **Missing** | Monitored item with no file (*arr "Wanted → Missing"). |
| **Upgrade / cutoff unmet** | Item that has a file below its quality profile's cutoff (*arr "Wanted → Cutoff Unmet"). |
| **Hunt** | Triggering an *arr search command for an item. |
| **Recently searched** | Item/group searched on an instance less than `research_after_hours` ago; skipped by selection (§7). §6.3 says "drop processed" for this. |
| **Hourly cap** | Max search commands per instance per clock hour (D-3, D-5). |

---

## 4. Architecture (reference and target)

Target shown below; reference implementation: one Python process = Waitress (8 threads) serving Flask + a background thread that
starts **one daemon thread per configured app type**, plus helper threads (hourly-cap reset, scheduler engine,
instance-list generator). All persistence is JSON files under `/config`. The UI is server-rendered Jinja shells
with vanilla JS that calls a JSON API.

```
 ┌───────────── container ───────────────────────────────────────────┐
 │  Web server (HTTP :9705) ── JSON API + static UI + SSE log stream │
 │        │ reads/writes                                             │
 │  /config/rn-huntarr.db  (SQLite: settings, state, history, ...)   │
 │        │                                                          │
 │  Supervisor (on change + every 15s: start/stop/restart loops)     │
 │      ──► loop per instance ─┐                                     │
 │          (sonarr 1, 2, …)   ├─► *arr REST APIs (X-Api-Key)         │
 │          (radarr 1, …)      ─┘                                    │
 │  Scheduler (every 60s)                                            │
 └───────────────────────────────────────────────────────────────────┘
```

- **ARCH-01** MUST run the web server and hunt engine in one deployable unit (single container).
- **ARCH-02** MUST run each instance's hunt loop independently so a slow/broken instance never blocks another.
- **ARCH-03** A supervisor MUST start a loop for each enabled instance with URL + key, stop loops for instances that are disabled/deleted, and restart loops that crash (with back-off), reacting to settings changes immediately and re-checking at least every 15 s.
- **ARCH-04** All configuration/state MUST live under one mounted directory (default `/config`, overridable by env var).
- **ARCH-05** Settings changes MUST take effect without restart (CFG-06).
- **ARCH-06** Graceful shutdown on SIGTERM/SIGINT within Docker's 10 s window: signal loops to stop (checked between items and during sleeps/command polling), close the HTTP server, join threads with timeouts.
- **ARCH-07** Stack (D-1): **.NET 10 (C#, LTS)**. ASP.NET Core for the HTTP API + SSE, serving the **Svelte 5** SPA as static files (D-10); one `BackgroundService` supervisor that runs a hunt loop (task) per instance, plus a hosted service for the scheduler (the hourly cap needs no clock, CAP-01); `HttpClientFactory` typed clients per *arr; **SQLite** (EF Core or Dapper) for all settings and state instead of JSON files (fixes the race/atomicity issues in §15); `ILogger` with a file sink per app (e.g. Serilog) for §13 logs.
- **ARCH-08** Persist all state in a single SQLite database `/config/rn-huntarr.db` (plus `/config/logs/`). Writes MUST be transactional; schema migrations versioned. Optionally the database is MariaDB instead (§27).

---

## 5. Configuration model

### 5.1 Instance settings (sonarr, radarr, lidarr)

**Decision D-5:** every search setting is **per instance** (upstream: per app, shared by all instances). So a
1080p and a 4K Sonarr can be tuned separately. Each app type also has an *app defaults* record with the same
search keys; a new instance is created from those defaults, and the UI offers "copy settings from…".

Every instance:

| Key | Type | Default | UI label / rule |
|---|---|---|---|
| `id` | UUID | generated | Stable key for state/history/stats; never shown |
| `name` | string | `"<App> 1"` | Friendly name, unique within the app type |
| `api_url` | string | `""` | Base URL, e.g. `http://sonarr:8989`. Trimmed, trailing `/` and `\` stripped on save; must be `http(s)://` |
| `api_key` | string | `""` | *arr API key (write-only in the UI, SEC-07) |
| `enabled` | bool | `true` | Toggle without deleting |
| `sleep_duration` | int s | `900` | "Time in seconds between cycles for this instance", 60–604800 |
| `hourly_cap` | int | `20` | "Maximum search commands per hour for this instance", 1–500 (D-3) |
| `monitored_only` | bool | `true` | Only hunt monitored items |
| `missing_count` | int | `1` | Missing *units* per cycle (unit depends on mode), 0–100; 0 disables |
| `upgrade_count` | int | `0` | Upgrade units per cycle, 0–100; 0 disables |
| `skip_future` | bool | `true` | Skip items whose release date is in the future **or unknown** (D-6) |
| `max_download_queue_size` | int? | `null` | Per-instance override of the general value (§5.2); `null` = inherit |
| `paused` | bool | `false` | Set by the scheduler or the dashboard Pause/Resume button (SCHED-05); separate from `enabled`. Not part of app defaults |
| `cap_override` | int? | `null` | Set by a scheduled "API limit" (D-11); persisted; `null` = use `hourly_cap`. Not part of app defaults |
| `import_path` | string? | `null` | Folder for automatic import (IMPORT-01), up to 500 characters, trimmed; empty = `null`. Not part of app defaults |

App-specific instance keys:

| App | Key | Default | Values / meaning |
|---|---|---|---|
| Sonarr | `missing_mode` | `episodes` | `episodes` \| `season_packs` \| `shows` — unit = episode / season / show |
| Sonarr | `upgrade_mode` | `episodes` | `episodes` \| `season_packs` |
| Radarr | `release_type` | `physical` | `physical`→`physicalRelease`, `digital`→`digitalRelease`, `cinema`→`inCinemas` date used for the "future" test |
| Lidarr | `missing_mode` | `artist` | `artist` \| `album` — unit = artist / album |
| Readarr *(dropped, D-20)* | *(none)* | | Missing unit = **author** (HUNT-RD-1); upgrade unit = book |

Upstream key names (for reference only, no import — D-7): `hunt_missing_items|movies|books`, `hunt_upgrade_items|movies|books`, `hunt_missing_mode` (values `seasons_packs` → now `season_packs`), `skip_future_episodes|releases`.

- **CFG-01** Settings MUST be validated server-side against the ranges above; invalid saves are rejected with field-level errors.
- **CFG-02** Unknown/missing settings fall back to app defaults, then built-in defaults (forward-compatible upgrades via DB migrations).
- **CFG-04** Max 9 instances per app; an app may have 0 instances (app then shows "not configured").
- **CFG-05** Instances are keyed by `id`; renaming keeps their history, state and stats.
- **CFG-06** Changing an instance's `sleep_duration` takes effect immediately: a sleeping loop re-plans its next cycle as last cycle end + the new value (D-16). Editing URL/key takes effect at its next cycle.
- **CFG-07** Deleting an instance soft-deletes it: its loop, state (STATE-08), strikes and stats are removed; its history stays until retention, shown as "`<name>` (deleted)".

### 5.2 General settings (`general`)

| Key | Default | UI | Notes |
|---|---|---|---|
| `research_after_hours` | 168 | Stateful Management → "Search an item again after N hours" (1–8760) | Per-item re-eligibility (D-4, §7) |
| `auth_mode` | `login` (D-9) | Security → Login / Local Bypass / No Login (values `login` \| `local_bypass` \| `no_login`) | Replaces upstream's two flags `local_access_bypass` / `proxy_auth_bypass` |
| `trusted_proxies` | `[]` | Security → "Trusted proxy IPs/CIDRs" | Only these may set `X-Forwarded-For` (SEC-04) |
| `ssl_verify` | true | "Verify SSL certificates" | Applies to all *arr calls |
| `api_timeout` | 120 s | Advanced, 10–600 | Per *arr request |
| `command_wait_delay` | 1 s | Advanced, min 1 | Poll interval for *arr command status |
| `command_wait_attempts` | 600 | Advanced, min 1 | Max polls before giving up |
| `max_download_queue_size` | -1 | Advanced "Max download queue size", min -1 | Upstream key `minimum_download_queue_size` (misnamed, DEF-14). -1 = disabled. Skip hunting for an instance if its queue ≥ value. Default for instances whose own value is `null` (§5.1) |
| `debug_mode` | false | System → "Enable verbose logging" | Switches log level to DEBUG live |
| `history_retention_days` | 90 | History → "Keep history for N days" (1–3650) | HIST-05 |
| `daily_download_limit_gb` | 0 | General → Downloads → "Daily download limit (GB)" (0–100000) | LIMIT-01. 0 = off |
| `public_url` | empty | Notifications → "Public URL" (http/https) | NOTIFY-06. Messages link to it; none when empty |
| `notify_offline_minutes` | 10 | Notifications → "Offline delay (minutes)" (5–120) | NOTIFY-05 |

Dropped upstream keys: `log_refresh_interval_seconds` (logs are streamed), `display_community_resources`, `check_for_updates`, `enable_notifications`, `notification_level`, `ui_theme` (non-functional upstream).

- **CFG-10** Saving general settings MUST apply log-level changes immediately.

### 5.3 Swaparr settings

*(Removed with Swaparr, D-29.)*

---

## 6. Hunt engine

### 6.1 Instance loop — `HUNT-LOOP`

Upstream runs one loop per *app type* that walks all its instances. Because settings (incl. sleep) are now per
instance (D-5), the target runs **one loop per enabled instance**. The supervisor (ARCH-03) starts/stops loops
as instances are added, enabled, disabled or deleted.

Each cycle, in order:

1. **HUNT-01** Reload the instance's settings and general settings. On failure wait 60 s and retry.
2. **HUNT-02** *(removed — state expiry is now per item, evaluated at selection time, §7; fixes DEF-01.)*
3. **HUNT-03** If the instance is paused → idle until resumed. (Disabled instances or ones without URL/key have no loop, ARCH-03.) A paused instance runs no hunts.
4. **HUNT-04** Connection check: `GET {url}/api/{v}/system/status` with `X-Api-Key`. Fail → log, mark instance offline in the UI, sleep, next cycle.
5. **LIMIT-02** Daily download limit check (§8.4): reached → skip to step 8. Then **HUNT-05** Hourly-cap check (§8.1). Exhausted → log "`<instance>` hourly cap reached N of M", skip to step 8.
6. **HUNT-06** Queue check: if the effective `max_download_queue_size` (instance value, else general) `≥ 0` and the queue `totalRecords ≥` it → skip to step 8. Queue-read errors → proceed anyway.
7. **HUNT-07** If `missing_count` > 0: run the app's *missing* strategy (§6.3). **HUNT-08** Then if `upgrade_count` > 0: run the *upgrade* strategy. Both stop early if the hourly cap runs out mid-batch.
8. **HUNT-09** *(removed with Swaparr, D-29.)*
9. **HUNT-10** Record cycle result and next-cycle time; expose both to the UI (status card) and log "Next cycle for `<instance>` at `<datetime>`".
10. **HUNT-11** Sleep `sleep_duration`, waking immediately on (a) shutdown, (b) a **manual "run now"** for this instance or its app (§8.3), (c) settings change.

Errors inside one step MUST be logged and MUST NOT abort the other steps or other instances.
- **HUNT-12** Saving an instance whose `api_url` matches another instance of the same app type MUST be rejected (it would double-search).
- **HUNT-13** "Run now" starts a cycle immediately but does not bypass the hourly cap or queue limit. If the instance is mid-cycle it is a no-op (the API reports `already_running`); if it is paused it is rejected.
- **HUNT-14** A newly started loop (app start, instance enabled/created) runs its first cycle after a random 0–30 s delay, so instances don't all hit their *arrs at once after a restart.

### 6.2 Common hunt rules

- **HUNT-20** Selection MUST be random among eligible, not recently searched candidates (spreads load and avoids always hitting the same items).
- **HUNT-21** `monitored_only` MUST filter on the item **and** its parent where the *arr exposes it (series/artist/author monitored).
- **HUNT-22** Future-release filter (`skip_future`): drop items whose relevant date is in the future **or missing** (D-6 — consistent across apps; upstream kept undated items for Lidarr/Readarr). Date fields: Sonarr `airDateUtc`, Radarr per `release_type`, Lidarr/Readarr `releaseDate`.
- **HUNT-23** As soon as the *arr accepts a search command (response contains a command `id`), MUST — whether or not the command later completes: record each item as searched (with timestamp) for the instance (§7), append a history entry (§10), increment the item stat counter (§11) by the number of items, and increment the hourly-cap counter by **1 per command** (D-3).
- **HUNT-28** Candidate selection MUST filter (monitored, future, recently-searched) **before** random sampling, so a cycle returns the requested count whenever enough eligible items exist (upstream samples first and can return fewer).
- **HUNT-24** Where the strategy waits for completion: poll `GET /api/{v}/command/{id}` every `command_wait_delay` s up to `command_wait_attempts`; `completed` = success, `failed`/`aborted` = failure, timeout = failure (logged). `delay ≤ 0` or `attempts ≤ 0` = don't wait. Waiting only paces the batch and logs the outcome; it never undoes HUNT-23.
- **HUNT-25** Every *arr request MUST send `X-Api-Key`, honour `api_timeout` and `ssl_verify`, and send a `User-Agent` identifying this app.
- **HUNT-26** List calls that page MUST retry each page up to 2 extra times with a 3 s back-off (6 s on timeout).
- **HUNT-27** Stop requests MUST be honoured between items and during command polling.

### 6.3 Per-app strategies

#### Sonarr (`/api/v3`)

**Missing — `episodes` mode (HUNT-SN-1)**
1. `GET wanted/missing?page=1&pageSize=1&includeSeries=true` → `totalRecords`.
2. Pick a random page (page size 100) and fetch it.
3. Filter monitored (episode **and** series), future (`airDateUtc`) and recently searched, **then** random-sample `missing_count` (HUNT-28); if the page yields too few, add another random page (max 3 pages).
4. Group by series; per series `POST command {name:"EpisodeSearch", episodeIds:[…]}`; wait (HUNT-24).
5. Per HUNT-23: mark each episode searched, history "`<Series> - SxxEyy - <Title>`", stats `hunted` +1 per episode.

**Missing — `season_packs` mode (HUNT-SN-2)** (recommended for torrent users)
1. Fetch **all** `wanted/missing` (pageSize 1000, all pages), filter monitored.
2. Group into (series, season) with missing-episode counts; drop processed keys `"{seriesId}_{season}"`; shuffle.
3. For up to `missing_count` seasons: `POST command {name:"SeasonSearch", seriesId, seasonNumber}`; mark processed; history "`<Series> - Season N (contains K missing episodes)`"; stats `hunted` +K, hourly cap +1; wait (HUNT-24).
4. **Gap:** this mode ignores `skip_future` upstream — replacement MUST apply it (exclude seasons whose missing episodes are all unaired).

**Missing — `shows` mode (HUNT-SN-3)**
1. `GET series`, filter monitored, shuffle, inspect up to 50 series: `GET episode?seriesId=X`, missing = `hasFile == false` (+monitored).
2. Drop processed series IDs; random-sample `missing_count` series.
3. Per series: future-filter its missing episodes, `EpisodeSearch` all of them; mark each episode and the series processed; history per episode + "`<Series> - Complete Series (N episodes)`"; stats `hunted` +N.

**Upgrade — `episodes` mode (HUNT-SN-4)**
Random page of `wanted/cutoff` (as HUNT-SN-1); drop unaired (always, regardless of `skip_future`) and processed, then sample `upgrade_count` (HUNT-28); group by series → `EpisodeSearch`, wait; mark searched (HUNT-23), stats `upgraded` +1/episode, history per episode (names from `includeSeries=true`, no extra calls).

**Upgrade — `season_packs` mode (HUNT-SN-5)**
Random page sample of `10 × upgrade_count` cutoff-unmet episodes, drop unaired, group by (series, season), drop recently-searched seasons, shuffle, take `upgrade_count` → `SeasonSearch`, wait; mark every episode processed, `upgraded` +1/episode, record the season key too; single history entry "`<Series> - Sxx - COMPLETE SEASON PACK`" (upstream does not skip recently searched seasons — DEF-09).

*(A `shows` upgrade mode exists in code but is not reachable from the UI; MAY expose it.)*

#### Radarr (`/api/v3`)

- **HUNT-RA-1 Missing:** `GET movie` (or `wanted/missing` where available, OPS-05); missing = `hasFile == false` (+ `monitored` if monitored_only); future filter on the `release_type` date field (movies without that date are dropped); drop processed; random-sample `missing_count`; one `POST command {name:"MoviesSearch", movieIds:[id]}` per movie (no wait). History "`<Title> (<Year>)`", `hunted` +1.
- **HUNT-RA-2 Upgrade:** `GET movie` + `GET qualityprofile`; build per-profile rank of qualities from profile `items` (groups share one rank); a movie is cutoff-unmet if it has a file and `rank(file quality) < rank(profile.cutoff)`. **The cutoff can be a quality *group* id** — the rank map MUST include group ids (upstream bug, DEF-07). SHOULD prefer `wanted/cutoff` where the Radarr version provides it, using the rank calculation as fallback. Drop recently searched, random-sample `upgrade_count`, `MoviesSearch` each, `upgraded` +1.

#### Lidarr (`/api/v1`)

- **HUNT-LI-1 Missing, `artist` mode:** fetch all `wanted/missing` albums (paged), filter album+artist monitored, future filter on `releaseDate`; group by `artistId`; drop processed artists; sample `missing_count` artists; per artist `POST command {name:"ArtistSearch", artistId}`; mark artist + each of its missing albums processed; history "`<Artist>`"; `hunted` + number of missing albums covered (STAT-01). 0.1 s gap between triggers.
- **HUNT-LI-2 Missing, `album` mode:** fetch and filter as LI-1, drop recently searched album IDs; sample `missing_count`; **one** `AlbumSearch {albumIds:[…]}` for the batch; history "`<Artist> - <Album>`" per album. Stats MUST be +1 per album (upstream increments once per batch — DEF-04).
- **HUNT-LI-3 Upgrade:** all `wanted/cutoff` albums (paged), monitored filter, drop processed, sample `upgrade_count`, one `AlbumSearch`; `upgraded`; history per album.

#### Readarr (`/api/v1`) — *Dropped from v1 (D-20); spec kept for a maintained fork*

- **HUNT-RD-1 Missing:** fetch `wanted/missing` (paged); group by `authorId`; drop processed authors; sample `missing_count` **authors**; per author `POST command {name:"BookSearch", bookIds:[all that author's missing books]}`; mark author processed; history "`<Author> - <Book>`" per book; `hunted` +1 per book. Monitored (book + author) and future filter on `releaseDate`. UI label MUST say "authors per cycle" (upstream says "books" — misleading). The author **and** each book searched are recorded as searched.
- **HUNT-RD-2 Upgrade:** `wanted/cutoff`, future filter (D-6), drop processed, sample `upgrade_count`, `BookSearch`, `upgraded`, history "`<Author> - <Book>`".

#### Whisparr v2 (`whisparr`, `/api/v3`, Sonarr-like) — *Deferred, not in v1 (D-2)*

- **HUNT-WH-1 Missing:** `GET wanted/missing?pageSize=1000&sortKey=airDateUtc&sortDirection=descending`, monitored filter, future filter on `airDateUtc` (undated kept), drop processed, sample, `EpisodeSearch {episodeIds:[id]}` **per item**; history "`<Title> - SxxEyy`"; `hunted` +1. Stop once the per-cycle count is reached.
- **HUNT-WH-2 Upgrade:** same against `wanted/cutoff`; `upgraded`.
- Only the first 1000 records are considered upstream — replacement SHOULD page or use random-page sampling.

#### Whisparr v3 / Eros (`eros`, `/api/v3`, Radarr-like) — *Deferred, not in v1 (D-2)*

- **HUNT-ER-1 Missing:** `search_mode=movie` → `GET movie`, missing = `hasFile == false`; `search_mode=scene` → `GET scene/missing?pageSize=1000`, falling back to movie mode on error. Monitored + future (`airDateUtc`) filters, drop processed, sample, search **one item per command**.
- **HUNT-ER-2 Upgrade:** movie mode → `GET movie` where `hasFile && qualityCutoffNotMet`; scene mode → `scene/cutoff?pageSize=1000` (fallback movie).
- **HUNT-ER-3 Search command:** the v3 API was unstable; upstream tries in order `MoviesSearch`, `MovieSearch`, each with int then string IDs, with and without `updateScheduledTask/runRefreshAfterSearch/sendUpdatesToClient:false`, and takes the first response containing an `id`. Replacement SHOULD detect the working command once per instance (cache) instead of trying 8 variants per item.

---

## 7. Stateful management (de-duplication) — `STATE`

**Decision D-4:** per-item re-eligibility replaces upstream's global wipe (which was also broken — DEF-01).

- **STATE-01** Per instance keep a table of searched entities `(instance_id, entity_type, entity_key, last_searched_at, search_count)`. Entity types/keys: `episode:{id}`, `season:{seriesId}_{season}`, `series:{id}`, `movie:{id}`, `album:{id}`, `artist:{id}`, `book:{id}`, `author:{id}`.
- **STATE-02** A candidate is *recently searched* — and MUST be skipped — if `now − last_searched_at < research_after_hours`. For grouped searches (season, series, artist, author) the candidate is skipped if the group key is recent.
- **STATE-03** Re-searching an item updates `last_searched_at` and increments `search_count`.
- **STATE-04** Changing `research_after_hours` applies immediately to all items (it is evaluated at selection time; nothing to recompute).
- **STATE-05** Manual reset (confirmation required) at three scopes: all instances, one app, one instance. API: `POST /api/state/reset {app?, instance_id?}`.
- **STATE-06** `GET /api/state/summary` → per instance: tracked count, count currently in cool-down, oldest/next item becoming eligible. Shown on the Settings → Stateful Management panel and per instance.
- **STATE-07** Rows older than `max(research_after_hours, 30 days)` MAY be pruned (they no longer affect selection).
- **STATE-08** Deleting an instance deletes its state.

---

## 8. Rate limiting

### 8.1 Hourly cap — `CAP`

- **CAP-00** The cap is **per instance** (D-5) and counts **search commands sent** to that *arr (D-3): one `EpisodeSearch`/`SeasonSearch`/`MoviesSearch`/`AlbumSearch`/`ArtistSearch`/`BookSearch` = 1, however many items it covers. (Upstream: per app type, counting items — one season pack could eat the whole cap.)
- **CAP-01** Counters are bucketed by clock hour (store `hour_start` with the count) so the bucket rolls over at :00 without a reset job and survives restarts. The bucket also counts items searched (for CAP-04 display only).
- **CAP-02** Checked before hunting **and** before every search command; when exhausted the batch stops (fixes DEF-05). Remaining items wait for the next cycle.
- **CAP-03** Log a warning at 80 % and when reached.
- **CAP-04** `GET /api/hourly-caps` → per instance `{instance_id, app, commands_this_hour, items_this_hour, limit, upgrade_commands_this_hour, upgrade_items_this_hour}`; dashboard shows "commands N / limit" per instance as a bar split by operation (CAP-06), the text red once the cap is reached, refreshed every 30 s or pushed.
- **CAP-06** The bucket also counts upgrade commands and items (`upgrade_commands`, `upgrade_items`; missing = total − upgrade; rows from before S54 count as missing). The Home bar shows missing searches in blue, upgrades in purple and the rest empty; hovering each part gives a tooltip ("Missing: N searches for M items this hour", "Upgrades: …", "N searches left this hour").
- **CAP-05** Effective cap = `cap_override` if set (SCHED-02), else the instance's `hourly_cap`.

### 8.2 Queue limit — see HUNT-06. Queue size = `totalRecords` of `GET queue?page=1&pageSize=1` (Sonarr/Radarr) or `totalRecords` / list length for Lidarr/Readarr v1 (whichever the response shape gives).

### 8.3 Manual "run now" — `RESET`

- **RESET-01** `POST /api/run-now/{app}` (all enabled instances of that app) and `POST /api/run-now/instance/{id}` wake the loop(s) to start a cycle within ~1 s. In-process signal (upstream used marker files `/config/reset/{app}.reset`).
- **RESET-02** Dashboard shows a "run now" button in each app card's header, for the card's primary instance (HOME-01).

### 8.4 Daily download limit — `LIMIT`

For capped connections (S50, at the user's request). Needs at least one SABnzbd instance (§21).

- **LIMIT-01** `daily_download_limit_gb` (§5.2) is a global limit in GB (1 GB = 1024³ bytes, as SABnzbd counts); 0, the default, turns it off.
- **LIMIT-02** Before each hunt (every instance, every cycle, including run now), add up today's downloads of every enabled SABnzbd instance with a URL and key (`server_stats` → `day`, SABnzbd's own "today"). When the total is at or above the limit, the cycle searches nothing and its result reads "Daily download limit reached (X of N GB); hunting resumes at midnight"; log once per day at INFO. From then on SABnzbd is not asked again until the next local day (server time zone), unless the limit is raised above what was reached. If an instance can't be read, hunting carries on (as HUNT-06) and a warning is logged; with no SABnzbd configured, the limit does not apply.
- **LIMIT-03** `GET /api/sabnzbd/daily-limit` → `{limit_gb, downloaded, reached, resumes_at, error}`; Settings → General → Downloads shows "Downloaded today: X of N GB", "Limit reached … Searching resumes <time>", or why it can't be checked. The Home SABnzbd card shows the same as a bar (green, amber from 80%, red once reached) while a limit is set.

### 8.5 Automatic import — `IMPORT`

At the user's request (S55 Sonarr, S56 Radarr and Lidarr): lets an *arr pick up files dropped in a folder outside its download clients.

- **IMPORT-01** An instance may have an `import_path` (§5.1), the folder as the *arr sees it, e.g. `/data/tv/`. Readarr (dropped, D-20) rejects it with a field error. `GET /api/status` returns it.
- **IMPORT-02** `POST /api/instances/{id}/import` sends the *arr's folder-scan command with `path` = `import_path`: Sonarr `DownloadedEpisodesScan`, Radarr `DownloadedMoviesScan`, Lidarr `DownloadedAlbumsScan` (each app's automatic import of a folder) and returns `{command_id}` without waiting for it; logged at INFO. 409 when the instance has no import folder, URL or key; 502 with an ArrErrors message when the *arr fails. It does not count against the hourly cap and ignores paused/enabled, as it is not a search.
- **IMPORT-03** The Home card shows a "Trigger automatic import of <folder>" button on each instance row that has an import folder; the result shows in the page's status line.
- **IMPORT-04** (at the user's request) When the primary SABnzbd is enabled and reachable, the Import folder field has a "Pick from SABnzbd categories" option: a list of its categories, each filling in its folder as SABnzbd sees it (a relative category folder under `complete_dir`, an empty one is `complete_dir`). `GET /api/sabnzbd/instances/{id}/category-folders` returns them. Typing a folder stays the default.

---

## 9. Swaparr (removed)

*Swaparr (SWAP-01–09) was removed in S31 (D-29). Section kept so numbering stays stable.*

---

## 10. History — `HIST`

- **HIST-01** Each hunt appends `{timestamp, display_name, entity_key, instance_id, app, operation: missing|upgrade, items_in_command, link_path}` (older rows may have app `swaparr` / operation `swaparr_removed`; they show under All). Instance name is joined at read time (renames keep history).
- **HIST-02** `GET /api/history?app=&instance_id=&search=&page=&page_size=` (no `app` = all) → `{entries[] (+how_long_ago "N minutes ago", link), total_entries, total_pages, current_page}`; page sizes 10/20/30/50/100/250/1000 (default 20); search is case-insensitive over name, instance name and id; page clamped to range.
- **HIST-03** `DELETE /api/history?app=&instance_id=` clears history (UI confirmation required).
- **HIST-04** UI History page: app tabs (All, each app; HIST-06), search box, page-size select, table *Processed Information · Operation · ID · Instance · How long ago*, prev/next pagination, Clear button, empty and loading states.
- **HIST-05** MUST have retention: `history_retention_days` (§5.2, default 90), pruned daily (upstream grows unbounded).
- **HIST-06** The History page has tabs All / Sonarr / Radarr / Lidarr in place of the app filter; search, page size and Clear apply to the open tab.
- **HIST-07** Each entry's name links to its page in the *arr app, opened in a new tab: Sonarr the series (`/series/{titleSlug}`), Radarr the movie (`/movie/{titleSlug}`), Lidarr the artist (`/artist/{foreignArtistId}`), albums included. The path is stored with the entry (`link_path`) and joined to the instance's current URL when read, so `link` is null for a row with no path yet (HIST-08), a deleted instance, or an instance with no URL; those show as plain text. Missing and upgrade entries link alike. Applies to the History page and the History tab of Home app cards.
- **HIST-08** Rows with no `link_path` (written before HIST-07, or when the *arr gave no slug) are backfilled at the start of each cycle, newest first, up to 1000 rows: Sonarr reads `series` plus `episode?episodeIds=` in batches of 100 (season and series keys map straight to their series), Radarr reads `movie`, Lidarr reads `artist` plus `album?albumIds=` in batches of 100 (albums link to their artist). A row looked up with no result gets `""` and isn't asked again; a failed lookup is logged as a warning and retried next cycle, and never stops the hunt.

## 11. Statistics & dashboard — `STAT`

- **STAT-01** Lifetime counters per instance (rolled up per app): `hunted` ("Searches Triggered", items) and `upgraded` ("Upgrades Triggered", items); +1 per item, consistently (fixes DEF-04).
- **STAT-02** `GET /api/stats` → `{apps:{app:{hunted, upgraded, instances:{id:{hunted, upgraded}}}}}`; `POST /api/stats/reset {app?, instance_id?}` resets an instance, an app or all (confirmation in UI).
- **STAT-03** Home dashboard ("Live Hunts Executed"): one tab per app (HOME-03; unconfigured apps dimmed) showing its primary instance (HOME-01) with connection status (online/offline/disabled/paused, `GET /api/status` checked with ≤5 s timeout), hunted/upgraded counters, hourly-cap meter, "run now" buttons, and an Open button that opens the instance URL in a new tab.
- **STAT-04** MUST show per instance: idle / running / sleeping, last cycle result, and "next cycle at".
- **STAT-05** Each Home app tab shows, as tiles under its header beside the hunted and upgraded counters, live library counts for its primary instance read from the *arr: Missing (`wanted/missing`, monitored), Upgrades (S59; was "Cutoff unmet": `wanted/cutoff`, monitored, field `cutoff_unmet`), Upcoming (`calendar`, next 7 days for Sonarr, 30 for Radarr/Lidarr) and Queued (§8.2). `GET /api/library-stats` → `[{instance_id, online, error, counts: {missing, cutoff_unmet, upcoming, upcoming_days, queue}}]`; a count the *arr has no endpoint for (404) is null and shown as "—". Refreshed once a minute; hidden when the instance can't be read.
- **STAT-06** Each configured app card on Home (not SABnzbd) has tabs **Queue** (default; was Overview: the download queue), **History**, **Upgrades** (UPG-01) and **Logs** (ALOG-02) (that app's history, 10 per page with prev/next and a link to the History page). The tabs have a card of their own, between the app tabs and the app's card (at the user's request; SABnzbd's and Prowlarr's too); the card header and numbers come next and stay on every tab. History is only fetched while its tab is open, and again each time it is reopened.

## 12. Scheduler — `SCHED`

- **SCHED-01** Schedule entries: `{id, hour, minute, days:[monday…sunday] (empty = every day), action, target, enabled}` with `target` = `global`, `app:<type>` or `instance:<id>`.
- **SCHED-02** Actions: `resume` (UI "Enable hunting"), `pause` (UI "Disable hunting"), `restore-cap`, `api-N` / "API Limits N" (UI offers 5, 10, 20, 30, 50, 100) which sets a **cap override** on the targeted instance(s) (D-11). The configured `hourly_cap` is never changed; the override stays until another schedule entry sets a new one or a `restore-cap` action clears it. The UI shows both values ("5 (scheduled) · configured 20") and a button to clear the override.
- **SCHED-03** Targets: `global` (all instances), one app (all its instances), or one instance (upstream UI offered instance targets the engine ignored — DEF-03).
- **SCHED-04** Engine checks every 60 s; an entry fires if enabled, today matches, and now is within [time, time+4 min). Each entry fires at most once per day; the last-fired date is persisted so a restart inside the window doesn't fire it twice. Missed windows (app down) are not caught up.
- **SCHED-05** Enable/disable MUST NOT destroy the user's own per-instance `enabled` choices (upstream flips every instance's `enabled` flag, so "enable" re-enables instances the user had deliberately disabled — DEF-02). Use the separate `paused` flag (§5.1); the dashboard also offers Pause/Resume per instance.
- **SCHED-06** Keep an in-memory (SHOULD be persisted) execution log of the last 50 runs `{timestamp, id, action, target, status: success|error|skipped|info, message}`; `GET /api/schedules/history`.
- **SCHED-07** API: CRUD on `/api/schedules` (validated).
- **SCHED-08** UI Scheduling page: hour/minute pickers, day checkboxes, action select, app/instance select (populated from configured instances), Add button, list of schedules with delete, empty state, execution history.
- **SCHED-10** The Scheduling page has two tabs: **Schedules** (the list, active scheduled API limits, and an "Add a schedule" button that opens the add form in a static modal: only Cancel or its close button shut it; Escape and clicking outside do nothing) and **History** (execution history).
- **SCHED-09** Schedule times use the container timezone (`TZ`); the UI shows the server time and zone next to the pickers.

## 13. Logs — `LOG`

- **LOG-01** Separate log files per app (`sonarr.log`, `radarr.log`, `lidarr.log`) plus system log (`rn-huntarr.log`); each line carries the instance name; format `YYYY-MM-DD HH:MM:SS - <logger> - LEVEL - message`; also to stdout. Level INFO, DEBUG when `debug_mode`.
- **LOG-02** MUST rotate (default 10 MB × 5 files per log) — upstream never rotates.
- **LOG-03** `GET /api/logs/stream?app=all|system|<app>&instance=<id>?` Server-Sent Events: on connect send the last ~5 KB, then tail new lines (≤100 lines per read), prefix `[APP]` in `all` mode, keep-alive comment every ~15 s, max 10 concurrent streams (429 beyond), `Cache-Control: no-cache`, `X-Accel-Buffering: no`.
- **LOG-04** UI Logs page: app selector (All, each app, System), instance filter, level filter, connection status indicator, auto-scroll toggle, client-side search with result count and clear, clear view button, level colouring. Lines MUST be rendered as text.
- **LOG-05** API keys MUST be redacted from all logs.
- **LOG-06** (S75, at the user's request) When a Sonarr/Radarr/Lidarr request fails without an HTTP response (connection refused or reset, response ended early, DNS, TLS), the log gets a Warning with the method, URL, the error kind and the full chain of exception messages, e.g. `GET http://sonarr:8989/api/v3/series/1 failed (ResponseEnded): An error occurred while sending the request. -> The response ended prematurely.`; with debug mode on, also the exception with its stack trace. The user still sees only the ArrErrors summary ("Could not connect." etc.). URLs carry no key (it's a header), so nothing is redacted.
- **ALOG-01** (S57, at the user's request) `GET /api/instances/{id}/arr-logs?after=<id>` reads the instance's own log (`GET /api/{v}/log?page=1&pageSize=100&sortKey=time&sortDirection=descending`) and returns the entries newer than `after`, oldest first: `{id, time, level, logger, message, exception}`. 409 with no URL or key, 502 with an ArrErrors message when the *arr fails.
- **ALOG-02** Home app cards get a third tab, **Logs**: the newest entries of one instance (a picker when the app has several), as text in a fixed-height, scrollable, resizable box coloured by level (debug/trace muted, warn amber, error/fatal red, exceptions under their entry). While the tab is open it asks for newer entries every 5 s and keeps the last 500; it follows new lines only when scrolled to the bottom. Closing the tab stops polling.
- **UPG-01** (S59, at the user's request) Sonarr, Radarr and Lidarr cards on Home get an **Upgrades** tab (Overview, History, Upgrades, Logs): every item the upgrade hunt will search at some point, i.e. the same list and filters the upgrade hunt uses (`wanted/cutoff`, or Radarr's library fallback; monitored when monitored_only; Sonarr aired only), ignoring recency. `GET /api/instances/{id}/upgrades` → `[{id, name, date, link}]` (whole list, by name; `link` = instance URL + item page path as HIST-07). The tab shows the card's primary instance (HOME-02) and has a search box, sortable Name and Aired/Released columns, 10 rows per page with icon prev/next and the total pending (or "N of M" while searching), and names linking to the item in the *arr. 409 with no URL or key, 502 with an ArrErrors message when the *arr fails.
- **HOME-01** (S60, at the user's request) Each of Sonarr, Radarr and Lidarr has one primary instance while it has any, as SAB-06: the first added is primary, Make primary on the app page (`POST /api/instances/{id}/primary`, 204/404) moves the flag, deleting the primary hands it to the first remaining instance by name, and a save never changes it (`primary` is read-only in instance bodies, and in `GET /api/status`). The app page marks the primary tab with ★. The migration makes each app's first instance by name primary.
- **HOME-02** A Home app card shows only its primary instance. Its header holds the name, status, counters and every action as icons: Open, Run now, Import (when a folder is set), Pause/Resume and Reset counters (that instance's). The Overview tab shows the hourly bar and the last result; Upgrades and Logs show the primary instance (no picker); History stays app-wide. Table rows inside Home cards (SABnzbd queue and history, History, Upgrades) have a hover. Bars draw their outline as a border, so the fill sits inside it and an empty bar looks the same size as a partly filled one.
- **HOME-03** (at the user's request) Home shows one app at a time, under a row of tabs in a fixed order (no reordering or collapsing): SABnzbd, Lidarr, Sonarr, Radarr, Profilarr, Prowlarr; SABnzbd, Profilarr and Prowlarr only once configured, an unconfigured *arr dimmed. Each tab is a tile with the app's icon (as in the sidebar), its name, a status dot (online, offline, paused…) and, for the *arrs while above zero, the wanted (missing) and upgrade (below cutoff) counts. The open tab is kept in this browser (the first tab when it's gone); arrow keys move between tabs. An *arr's tab shows its header and actions, then its numbers as tiles (Hunted, Upgraded, Wanted, Upgrades, Upcoming, Queued), the hourly bar and last result, then its own tabs (Queue, History, Missing, Upgrades, Discover, Logs). The *arrs' status and counts are polled whichever tab is open, so the tiles stay current; Profilarr and Prowlarr only while their tab is open.
- **HOME-04** (at the user's request) Each Home app tile has an open icon at its right edge that opens the app's own web page (its primary instance's URL) in a new tab, without switching tabs first. It is a link beside the tab button, not inside it.
- **UPG-03** (S87, at the user's request) Each Upgrades row has, before its ignore button, the two searches the *arrs offer: **Automatic search** (search icon) → the library search for that episode, movie or album (LIB-11/12/13: `POST /api/instances/{id}/episodes|movies|albums/{item_id}/search`; the *arr grabs the best release itself), and **Manual search** (release-list icon) → the interactive search modal (LIB-17/19/21) to pick and grab a release. Both are manual: not capped, not in History. The result ("Search started for …", the grab, or the error) shows in the tab's footer. No API change: upgrade item ids are the *arr's episode, movie and album ids.
- **UPG-02** Each Upgrades row ends with an ignore button. A confirmation modal names the item (Cancel / Ignore); Ignore calls `POST /api/instances/{id}/upgrades/{item_id}/ignore`, which unmonitors the item in the *arr (Sonarr `PUT episode/monitor`, Radarr `PUT movie/editor`, Lidarr `PUT album/monitor`, all `monitored: false`) and logs it; the row leaves the list. 204 on success; errors as UPG-01, shown in the modal.
- **MISS-03** (S99, at the user's request) The Missing tab of a Sonarr, Radarr or Lidarr card has a sortable **Searches** column: how many times the hunt has searched that episode, movie or album (STATE-01's `search_count`, counted for the item's own key also when a season or artist search covered it; 0 when never). `GET /api/instances/{id}/missing` items carry `searches`. Manual searches (UPG-03, LIB-11/12/13) aren't counted, and a search-state reset starts it again at 0.

## 14. Authentication & user — `AUTH`

- **AUTH-01** Three modes (General → Security):
  - **Login** — session required for everything except static assets, login, setup, health.
  - **Local bypass** — no login for clients in 127.0.0.0/8, ::1, 10/8, 172.16/12, 192.168/16, fc00::/7, fe80::/10; others must log in. A request that carries `X-Forwarded-For`/`Forwarded` but comes from a proxy **not** in `trusted_proxies` MUST NOT be treated as local (otherwise an untrusted reverse proxy on the LAN makes every internet visitor "local").
  - **No login** — auth disabled; intended behind an SSO reverse proxy. Selecting it MUST show a warning.
  - **Default is Login** (D-9: standalone on LAN).
- **AUTH-02** First run (no user) → **Setup** wizard: create account (username ≥3 chars, password ≥8 chars, confirm) → choose auth mode (default Login) → optional 2FA → done. The wizard MUST also run when No-login is later switched back to Login with no user.
- **AUTH-03** Login: username + password (+ 6-digit TOTP if enabled); response distinguishes "2FA required"; session cookie `HttpOnly`, `SameSite=Lax`, sliding 7-day expiry, 30-day absolute lifetime (SEC-03); logout clears it. Unauthenticated page requests → redirect to `/login`; API → 401 JSON.
- **AUTH-04** User page: change username (requires password), change password (requires current), enable 2FA (QR code + secret with copy button, verify code to activate), disable 2FA (requires password **and** current code).
- **AUTH-05** In bypass modes the UI hides the user menu (`GET /api/auth/mode` → `{mode, authenticated}`).
- **AUTH-06** Recovery: starting the container with env `RESET_AUTH=true` deletes the user (incl. 2FA), sets `auth_mode=login` and reopens the setup wizard; all other settings are kept. Logged as a warning; the env var must be removed afterwards.

### 14.1 Security requirements (from upstream audit — must be fixed, not ported)

Upstream ships 5 critical / 14 high findings (`SECURITY-AUDIT.md`). The replacement MUST:

- **SEC-01** Generate a random secret key on first run and persist it (upstream hardcodes `dev_key_for_sessions`).
- **SEC-02** Hash passwords with bcrypt/argon2 (upstream: salted single SHA-256). Store the username in clear (upstream hashes it, which breaks display).
- **SEC-03** Persist sessions (or use signed tokens) so restarts don't log everyone out; bound absolute lifetime.
- **SEC-04** Only trust `X-Forwarded-For` from configured trusted proxies; otherwise use the socket address for local-bypass decisions.
- **SEC-05** CSRF protection on all state-changing endpoints; no wildcard CORS.
- **SEC-06** Never render server/user data with `innerHTML` (logs, queue item names, settings values, errors, schedules); add a strict CSP and standard security headers.
- **SEC-07** Never return API keys to the browser in clear after save (mask; send only on explicit reveal or not at all).
- **SEC-08** Rate-limit login; generic error messages (no username enumeration).
- **SEC-09** Test-connection endpoints accept only http/https, return sanitised errors (limit SSRF blast radius).
- **SEC-10** Container runs as non-root (PUID/PGID), config files `0600`.
- **SEC-11** Validate every API input (types, ranges from §5) server-side.

## 15. Known upstream defects (do NOT replicate)

| ID | Defect | Required behaviour |
|---|---|---|
| DEF-01 | The stateful lock expiry (`check_expiration`) is **never called**, so processed IDs are never auto-reset; the loop's `check_state_reset` only clears an unused legacy store (`/config/state/...`). | Per-item expiry evaluated at selection (STATE-02). Single state store. |
| DEF-02 | Scheduler enable/disable rewrites every instance's `enabled` flag. | SCHED-05. |
| DEF-03 | Scheduler UI offers per-instance targets the engine ignores (`sonarr-1` → `/config/sonarr-1.json` doesn't exist → silent no-op). Load defaults omit whisparr/eros. | SCHED-03. |
| DEF-04 | Stats inconsistencies: Sonarr episodes mode double-counts `hunted`; Lidarr album mode counts once per batch. | One increment per item searched. |
| DEF-05 | Hourly cap checked only before an instance; a batch can overshoot. Cap counts items, not requests. | CAP-02/03. |
| DEF-06 | `ssl_verify` ignored by most Sonarr/Swaparr calls (raw `requests.get` without `verify`). | HUNT-25 everywhere. |
| DEF-07 | Radarr cutoff calc ignores quality-group ids as cutoff → those movies never upgraded. | HUNT-RA-2. |
| DEF-08 | Swaparr strike files are per app not per instance; queue ids from different instances collide. | Per-instance state. |
| DEF-09 | Sonarr season-pack missing mode ignores future filter; season-pack upgrade ignores processed state. | HUNT-SN-2/5. |
| DEF-10 | Whisparr v2/Eros read only the first 1000 wanted records. | Page or random-page sample. |
| DEF-11 | Settings saved as raw JSON with no validation; concurrent writers (UI + scheduler) can clobber each other; history files rewritten whole on every entry. | Validated, atomic, ideally DB-backed. |
| DEF-12 | Logs never rotate; history never pruned. | LOG-02, HIST-05. |
| DEF-13 | Duplicate/dead route modules (`*_routes.py` vs `apps/*.py`, `routes.py`, Svelte stubs) and dead settings. | Clean single implementation. |
| DEF-14 | `minimum_download_queue_size` is actually a maximum. | Named `max_download_queue_size`. |
| DEF-15 | Swaparr is skipped for an instance whenever the hourly cap is hit or the queue is over the limit (`continue` before Swaparr). | HUNT-09: Swaparr independent of hunt gating. |

## 16. HTTP API

JSON over `/api`, described by an OpenAPI document (`/api/openapi.json`) so it can be scripted. Auth per §14
(session cookie for the UI; an optional API key header MAY be added later). Upstream paths are listed for reference only — no compatibility needed (D-7).

| Method & path | Purpose | Upstream equivalent |
|---|---|---|
| `GET /ping` | Health → `{"status":"OK"}` (no auth) | same |
| `GET /api/system/info` | Version, server time + TZ, uptime | `/version.txt` |
| `GET /api/system/load` | Resource use, last 60 s (SYS-01) | — |
| `GET/PUT /api/settings/general` | General settings (§5.2) | `/api/settings/general` |
| `GET/PUT /api/apps/{app}/defaults` | App default search settings (§5.1) | — |
| `GET/POST /api/apps/{app}/instances` | List / create instances (API key never returned, SEC-07) | `/api/settings/{app}` |
| `GET/PUT/DELETE /api/instances/{id}` | Read / update / delete one instance | — |
| `POST /api/instances/test-connection {app, api_url, api_key?, instance_id?}` | Probe `system/status`; `{success, message, version}` with friendly errors (DNS, refused, 401 bad key, 403, 404 not an *arr, 5xx, timeout). `instance_id` reuses the stored key | `/api/{app}/test-connection` |
| `GET /api/status` | Per instance: name, URL, enabled, paused, online, loop state, last/next cycle | `/api/status/{app}`, `/api/configured-apps` |
| `POST /api/run-now/{app}`, `POST /api/run-now/instance/{id}` | §8.3 | `/api/cycle/reset/{app}` |
| `GET /api/stats`, `POST /api/stats/reset` | §11 | same |
| `GET /api/hourly-caps` | §8.1 | same |
| `GET /api/library-stats` | live library counts per instance (STAT-05) | — |
| `GET /api/state/summary`, `POST /api/state/reset` | §7 | `/api/stateful/*` |
| `GET/DELETE /api/history` (`?app=&instance_id=&search=&page=&page_size=`) | §10 | `/api/history/{app}` |
| `GET/POST /api/schedules`, `PUT/DELETE /api/schedules/{id}`, `GET /api/schedules/history` | §12 | `/api/scheduler/*` |
| `POST /api/instances/{id}/pause`, `POST /api/instances/{id}/resume` | Manual pause/resume (SCHED-05) | — |
| `POST /api/instances/{id}/import` | Automatic import from a folder (IMPORT-02) | — |
| `DELETE /api/instances/{id}/cap-override` | Clear a schedule's cap override (SCHED-02) | — |
| `GET/POST /api/sabnzbd/instances`, `PUT/DELETE /api/sabnzbd/instances/{id}` | SABnzbd instances (§21; key never returned) | — |
| `POST /api/sabnzbd/test-connection {api_url, api_key?, instance_id?}` | Probe the queue; `{success, message, version}` | — |
| `GET /api/sabnzbd/instances/{id}/queue?page=&page_size=` | `{online, error, queue, speeds}` (SAB-03, SAB-15, SAB-16) | — |
| `GET /api/sabnzbd/instances/{id}/stats` | `{online, error, stats: {day, week, month, total}}` in bytes (SAB-07) | — |
| `GET /api/sabnzbd/daily-limit` | `{limit_gb, downloaded, reached, resumes_at, error}` (LIMIT-03) | — |
| `GET /api/sabnzbd/instances/{id}/history?page=&page_size=` | `{online, error, history: {entries, total_entries, total_pages, current_page}}`; page sizes as HIST-02 (SAB-08) | — |
| `POST /api/sabnzbd/instances/{id}/pause`, `…/resume`, `…/queue/{item_id}/pause`, `…/queue/{item_id}/resume` | SAB-04 | — |
| `DELETE /api/sabnzbd/instances/{id}/history/{item_id}` | SAB-09 | — |
| `POST /api/sabnzbd/instances/{id}/primary` | Make this the primary instance, shown on Home (SAB-06) | — |
| `GET /api/logs/stream` | SSE log stream (§13) | `/logs` |
| `GET /api/instances/{id}/arr-logs` | The instance's own log (ALOG-01) | — |
| `GET /api/instances/{id}/series`, `GET /api/instances/{id}/series/{series_id}/episodes` | Sonarr library (LIB-01) | — |
| `GET /api/instances/{id}/movies` | Radarr library (LIB-03) | — |
| `GET /api/instances/{id}/artists`, `GET /api/instances/{id}/artists/{artist_id}/albums` | Lidarr library (LIB-05) | — |
| `GET …/series/{series_id}`, `…/movies/{movie_id}`, `…/artists/{artist_id}`, `…/albums/{album_id}/tracks`, `GET /api/instances/{id}/cover/{path}` | Library detail pages and cover art (LIB-07) | — |
| `PUT …/series/{series_id}/monitored`, `…/series/{series_id}/seasons/{season}/monitored`, `…/movies/{movie_id}/monitored`, `…/artists/{artist_id}/monitored`, `…/albums/{album_id}/monitored` | Library monitored toggles (LIB-08) | — |
| `PUT /api/instances/{id}/episodes/{episode_id}/monitored`, `DELETE …/episodes/{episode_id}/file`, `POST …/episodes/{episode_id}/search` | Sonarr episode actions (LIB-11) | — |
| `GET /api/search?q=&library=&deep=` | Global search across all libraries (LIB-26/44) | — |
| `GET /api/instances/{id}/calendar?start=&end=` | Sonarr episodes airing, or Radarr movies or Lidarr albums released, in a range (LIB-22, LIB-23, LIB-24) | — |
| `GET /api/instances/{id}/episodes/{episode_id}/releases`, `GET …/movies/{movie_id}/releases`, `GET …/albums/{album_id}/releases`, `POST /api/instances/{id}/releases` | Sonarr / Radarr / Lidarr interactive search and grab (LIB-17, LIB-19, LIB-21) | — |
| `DELETE /api/instances/{id}/movies/{movie_id}/file`, `POST …/movies/{movie_id}/search` | Radarr movie actions (LIB-12) | — |
| `DELETE /api/instances/{id}/albums/{album_id}/files`, `POST …/albums/{album_id}/search` | Lidarr album actions (LIB-13) | — |
| `GET /api/instances/{id}/upgrades` | Upgrade candidates (UPG-01) | — |
| `POST /api/instances/{id}/upgrades/{item_id}/ignore` | Unmonitor one candidate (UPG-02) | — |
| `POST /api/instances/{id}/primary` | Make the instance its app's primary (HOME-01) | — |
| `POST /api/auth/login`, `POST /api/auth/logout`, `POST /api/auth/setup`, `GET /api/auth/mode` | §14 | `/login`, `/logout`, `/setup`, `/api/get_local_access_bypass_status` |
| `GET /api/user`, `PUT /api/user/username`, `PUT /api/user/password`, `POST /api/user/2fa/setup`, `POST /api/user/2fa/verify`, `POST /api/user/2fa/disable` | §14 | `/api/user/*` |

## 17. Web UI — `UI`

- **UI-01** Single-page app with left sidebar: **Home**, **Apps** (sub-nav: Sonarr, Radarr, Lidarr, SABnzbd), **History**, **Logs**, **Scheduling**, **Settings**, **User** (hidden in bypass modes), version in footer.
- **UI-02** App page per app: "App defaults" form plus one card per instance. Each instance card: connection (name, URL, API key write-only, enabled toggle, **Test Connection** with inline result + version), its Search Settings and Additional Options (§5.1), status line (online, state, next cycle, cap usage), **Run now**, **Reset state**, remove. **Add Instance** (max 9) pre-fills from app defaults or "copy from…". Every field has a help tooltip.
- **UI-03** Save/Reset buttons enabled only when the form is dirty; warn on navigating away with unsaved changes.
- **UI-04** Settings page: System (debug, server time/TZ), Stateful Management (re-search hours + summary + reset all), Security (auth mode, trusted proxies, SSL verify), Advanced (§5.2), History retention.
- **UI-05** Dark theme default; responsive/mobile layout.
- **UI-07** The Settings page is split into tabs: **General** (System, History retention), **Search state** (Stateful Management), **Security**, **Advanced**. It stays one form: Save and Reset cover every tab, and a tab with a field error is marked with a red dot.
- **UI-08** The app pages (Sonarr, Radarr, Lidarr) have one tab per instance and a last **App defaults** tab; the SABnzbd page has one tab per instance (the primary marked ★). "Add instance" sits in the page header and opens a "New instance" tab; saving it selects the new tab, removing an instance selects the first tab.
- **UI-09** Every form control (text, number, password, search, select, textarea, checkbox, radio, button) uses one shared style from `app.css`: the same height, radius, border, hover and focus ring, with short transitions (none under `prefers-reduced-motion`). Pages only lay controls out. Buttons come in primary, secondary, danger and link variants. Fieldsets are flat sections with an uppercase caption and a divider.
- **UI-10** The sidebar footer links to the GitHub project (https://github.com/rniemand/rn-huntarr) and the Docker Hub image (https://hub.docker.com/repository/docker/niemandr/rn-huntarr), opened in a new tab (`rel="noopener noreferrer"`).
- **UI-11** Modals are static (`components/Modal.svelte`): only the close button or the form's Cancel shut them; Escape and clicks outside do nothing. Their content is recreated on each open.
- **UI-13** A sidebar footer button switches between the dark and light themes; the choice is kept in the browser (`localStorage`), and dark stays the default (UI-05).
- **UI-14** (S97, at the user's request) Every icon button in a table row or a tab panel (the Home cards' tabs, SABnzbd's queue, the Prowlarr search, library tables) is the bare icon: no border, background or padding, one size (1.5rem; 40 px on touch screens, MOB-07), muted, red for destructive actions, accent for the main one; hover turns it the accent colour. One rule in `app.css`; components don't size their own row buttons. Card header icon rows keep their bordered buttons.
- **UI-15** (S98, at the user's request) A button that starts a search shows a spinner in place of its icon, and is disabled, until the search has finished (the server waits for the *arr's command to complete, polling each second for up to 3 minutes; a failed command is an error), so a second click can't send the same search again: a Missing/Upgrades row's automatic search (UPG-03), the Search button on a Radarr movie, Lidarr album or Sonarr episode in the library, and an *arr card's Run now (also while that instance's cycle is running).
- **UI-16** (at the user's request) On desktop the sidebar's Apps heading folds the app links away and back (a chevron shows which); the choice is remembered in this browser. Folded, the app page you're on still shows. The phone menu always lists the apps.
- **UI-17** (at the user's request) Every paged table (History, a Home card's history, SABnzbd history, Wanted, Discover) has First beside Previous, to jump back to page 1; it's disabled on page 1.
- **UI-18** (at the user's request) In the sidebar, Sonarr, Radarr and Lidarr each have a media browser icon at the right edge of their row, in line with the Sign out button, that opens the library of the app's primary instance (HOME-01). An app with no instance has none.
- **UI-19** (at the user's request) On desktop, while the Apps group is folded (UI-16), a line of icons in its place opens the Lidarr, Radarr and Sonarr media browsers (the same targets as UI-18). An app with no instance has none.
- **UI-12** The User page has tabs **Account** (username and password, each with a Change button) and **Two-factor** (status with Set up / Turn off). Every change happens in a static modal; errors stay in the modal, success closes it and shows a note on the tab.
- **UI-06** All destructive actions (reset stats/state/strikes, clear history, delete schedule, remove instance) require confirmation.

## 18. Deployment & non-functional — `OPS`

- **OPS-01** Docker image (based on the official .NET runtime image, multi-arch amd64/arm64), port **9705** (env `PORT`), volume `/config`, env `TZ` (image includes tzdata/ICU), `PUID`/`PGID` (entrypoint chowns `/config` then drops to that user; the app never runs as root, SEC-10; a plain Docker `user:` also works); healthcheck on `/ping`; restart-safe.
- **OPS-02** On-disk layout:
  ```
  /config/rn-huntarr.db        SQLite: settings, instances, state, stats, caps, history, schedules, sabnzbd, user, sessions
  /config/data-protection/     ASP.NET Core key ring (cookie/session signing, SEC-01)
  /config/logs/*.log           rotating logs (§13)
  ```
- **OPS-03** No import of newtarr/Huntarr config (D-7). A fresh start opens the setup wizard.
- **OPS-04** Resource use: idle CPU ≈ 0; memory SHOULD stay < 150 MB with 4 apps × 9 instances.
- **OPS-05** Reasonable load on *arr: never fetch full libraries more often than once per cycle per instance; prefer `wanted/*` endpoints with random-page sampling.
- **OPS-06** xUnit tests for every selection strategy, the cap/state logic, using recorded *arr API fixtures; integration tests against real Sonarr/Radarr/Lidarr containers (Testcontainers) in CI.
- **OPS-07** The reference implementation is **GPL-3.0**. Build from this spec rather than copying its code; if any code is ported, this project must be GPL-3.0 too.

## 19. Decisions

Agreed with the project owner on 2026-12-09.

| ID | Decision | Affects |
|---|---|---|
| D-1 | Stack: **.NET (C#)**, ASP.NET Core + hosted services + SQLite | ARCH-07/08, OPS-01/02 |
| D-2 | Apps in v1: **Sonarr, Radarr, Lidarr, Readarr** (Readarr later dropped, D-20). Whisparr v2/v3 deferred (spec kept, marked *Deferred*) | §2, §6.3 |
| D-3 | Hourly cap counts **search commands sent**; items searched shown alongside | §8.1, HUNT-23 |
| D-4 | Re-search is **per item**, N hours after its last search (no global wipe) | §7 |
| D-5 | Search settings, sleep and hourly cap are **per instance**; app-level defaults seed new instances; one loop per instance | §5.1, §6.1, §8.1 |
| D-6 | `skip_future` also skips items with **no** release date, for every app (decided by spec author: gentler on indexers; revisit if users miss items) | HUNT-22 |
| D-7 | **No import** of an existing newtarr/Huntarr config | OPS-03, §16 |
| D-8 | *(superseded by §26)* **No notifications** in v1 | §2.2 |
| D-9 | Main deployment is **standalone on LAN** → default auth mode is **Login** with setup wizard | §5.2, AUTH-01/02 |
| D-10 | UI: **Svelte 5** SPA, built to static files and served by ASP.NET Core | ARCH-07, §17 |
| D-11 | Scheduled "API limit" sets a **temporary override**; the configured cap is kept | SCHED-02, CAP-05 |
| D-12 | *(superseded by D-29)* Swaparr: **global thresholds + per-instance opt-in** | §5.1, §5.3, §9 |
| D-13 | Scheduler pause stops hunts (and formerly Swaparr) for the instance (decided by spec author) | HUNT-03 |
| D-14 | Target current stable *arr releases (Sonarr v4, Radarr v5, Lidarr v2, Readarr 0.4; live checks so far ran on Sonarr 4.0.20, Radarr 7.0.3, Lidarr 3.1.6); prefer `wanted/*` endpoints (decided by spec author) | §6.3, OPS-05 |
| D-15 | `auth_mode` stored/sent as `login` \| `local_bypass` \| `no_login` (decided during S02) | §5.2, AUTH-01 |
| D-16 | A settings change wakes a sleeping loop only to re-plan its sleep (next cycle = last cycle end + `sleep_duration`); it never starts a hunt by itself (decided during S06) | CFG-06, HUNT-11 |
| D-17 | Sonarr's `wanted/missing` and `wanted/cutoff` return only monitored episodes unless `monitored=false`, which returns only unmonitored ones; there is no "all". With `monitored_only = false` the Sonarr `episodes` mode therefore still searches monitored episodes only (the series-monitored filter is lifted). Found against Sonarr 4.0.20 during S09 | HUNT-21, HUNT-SN-1, HUNT-SN-4 |
| D-18 | Sessions are self-contained Data Protection cookies (key ring in `{CONFIG_DIR}/data-protection`), checked on every request against the account's security stamp (so RESET_AUTH and later password changes end them) and a 30-day sign-in time; sliding 7 days. Passwords: bcrypt cost 12 with SHA-384 pre-hash (no 72-byte limit). CSRF: ASP.NET antiforgery, token in a readable `XSRF-TOKEN` cookie echoed as `X-CSRF-Token` on every non-GET request, **including login and setup**; failure → 400. Login/setup rate limit: 5 per minute per client IP → 429 (decided during S12) | AUTH-03, SEC-01, SEC-02, SEC-03, SEC-05, SEC-08 |
| D-19 | Lidarr's `wanted/missing` / `wanted/cutoff` behave like Sonarr's (D-17): monitored albums only unless `monitored=false`. With `monitored_only = false` Lidarr therefore still searches monitored albums only (the artist-monitored filter is lifted). In `artist` mode the cool-down is checked on the artist key only; an `ArtistSearch` counts (STAT-01) and records the artist's released, monitored missing albums. Found against Lidarr 3.1.6 during S18 | HUNT-21, HUNT-LI-1, STAT-01 |
| D-20 | **Readarr dropped from v1** (resolves Q-7). The last images (0.4.18/0.4.19, June 2025) can't add authors or books because their metadata server (`api.bookinfo.club`) is gone, so nothing could be tested. The `readarr` enum value and any existing rows stay (no migration); the API answers 404 for it, the engine never runs a Readarr instance, and the UI doesn't show it. §6.3 Readarr is kept for a maintained fork. Owner decision during S19 | §2, D-2, §6.3, Q-7 |
| D-21 | Bypass modes (S22): the client address comes from the socket, or from `Forwarded` (preferred) / `X-Forwarded-For` only when the socket peer is in `trusted_proxies`, taking the rightmost hop that isn't itself a trusted proxy; an unparsable hop, or forwarding headers from an untrusted peer, make the request non-local. The resolved address also feeds the login rate limit and logs. Trusted proxies are read per request, so changes need no restart. A request let in by a bypass has no username (`GET /api/auth/mode` → `authenticated: true, username: null`); a real session keeps its username. With no account the wizard runs in Login and Local-bypass modes but not in No-login mode, and switching No-login back to Login with no account reopens it (AUTH-02). State-changing requests still need the CSRF header in every mode | AUTH-01, AUTH-02, AUTH-05, SEC-04, SEC-05 |
| D-22 | TOTP (S23): RFC 6238 HMAC-SHA1, 30 s, 6 digits, 160-bit secret, ±1 step for clock drift; a code's step is stored and codes at or before it are refused (no replay). Setup hands out a pending secret (QR as a PNG data URL plus the base32 key) that only becomes active once a code from it verifies. Login answers a wrong password with the usual error, and only once the password is right with `401 {two_factor_required: true}` (no code sent, or a wrong one). Username/password change and 2FA verify/disable share the 5-per-minute sign-in limit; a password change rotates the security stamp (other sessions end, this one is re-issued). `/api/user` needs a real session: a bypassed request gets 403 | AUTH-03, AUTH-04, AUTH-05, SEC-08 |
| D-23 | *(superseded by D-29)* Swaparr details (S24): the queue is read with the app's include flag (`includeSeries` / `includeMovie` / `includeAlbum`) so names are titles; a missing or unparsable `timeleft` counts as ETA 0. Strikes are never reset while the item stays in the queue. The queued grace timer is kept on the strike row. Removal re-counts as a strike and needs `strikes + 1 ≥ max_strikes`; a failed DELETE keeps the strikes and is retried next cycle. Re-remove restarts that release's 7-day window. History gets one row per removal (`entity_key` `queue:<id>`, 1 item) and stats a lifetime `swaparr_removed` counter. Dry run keeps striking and logs "Would Remove" every cycle but writes no history, stats or removed-items. A Swaparr error is added to the cycle's status line and doesn't fail the hunt | SWAP-01–06, SWAP-09 |
| D-24 | *(superseded by D-29)* Swaparr API (S25): `GET /api/swaparr/status` also returns `instances` (id, app, name, `swaparr_enabled`, `paused`, tracked `items` with queue id, name, last-seen status, strikes, last strike; most strikes first) for the page. `total_tracked` = tracked rows (incl. queued items in their grace hour), `currently_striked` = rows with ≥ 1 strike, `removed` = lifetime count. `POST /api/swaparr/reset` takes `{instance_id}` / `{app}` / nothing like the other resets (an unknown id deletes 0) and clears strikes only: removed-items records stay, so a removed release that comes back is still re-removed. The opt-in toggle is the instance's `swaparr_enabled` via `PUT /api/instances/{id}` | SWAP-07, SWAP-08 |
| D-25 | Scheduler (S26): `api-N` accepts N from 1 to 500 (the hourly-cap range; the UI offers 5–100). Days are stored lower-case, Monday first, without duplicates. A window that crosses midnight (e.g. 23:58) fires for the day it started, matched against that day's weekday. Changing an entry's hour or minute clears its last-fired date so the new time can fire today. `PUT /api/schedules/{id}` updates only the fields sent. Run statuses: `success`; `skipped` (an app or global target with no instances); `error` (a deleted instance target or an unknown action/target). The execution log is persisted (`schedule_runs`, last 50); `GET /api/schedules/history` returns it newest first, with the entry's `id`. Schedule changes are logged to the system log | SCHED-01–07, SCHED-09 |
| D-26 | Ops (S28): `/api/openapi.json` (OpenAPI 3, generated) needs a session like the rest of `/api`. Integration tests against real *arr containers run in a separate CI job (`RNH_INTEGRATION=1`) and are skipped in the default `dotnet test`. The app uses workstation, non-concurrent GC to meet OPS-04 (measured 113 MiB with 27 instances) | §16, OPS-04, OPS-06 |
| D-27 | SABnzbd (S29, added after v1 at the user's request): a separate `sabnzbd_instances` table and `/api/sabnzbd` endpoints, not an `ArrApp`, because it has no search settings, loop, state or history. Delete is a hard delete. Calls reuse the *arr HttpClients (SSL verify, no redirects, `api_timeout`). The key goes in the `apikey` query parameter (SABnzbd has no header), which the log redaction already masks. A wrong key is a plain-text 403 in SABnzbd 5 and `{"status": false, "error"}` in older versions; both read "the API key is wrong". The queue shows the first 100 items; the item count is the largest of the list length, `noofslots` and `noofslots_total` (5.1 leaves paused items out of the latter). The page polls every 3 s while open; nothing runs in the background | SAB-01–05 |
| D-28 | SABnzbd queue moved to Home (S30, at the user's request): polling on the Apps page reset cards while editing. Only the primary instance's queue is shown; other instances are connection settings only for now. Primary is a column on `sabnzbd_instances`, set only by `POST /api/sabnzbd/instances/{id}/primary`, so it cannot be cleared or doubled by a save; the migration makes the first existing instance (by name) primary | SAB-03, SAB-05, SAB-06 |
| D-29 | Swaparr removed (S31, at the user's request: not used). Its code, API (`/api/settings/swaparr`, `/api/swaparr/*`), page, per-instance `swaparr_enabled` and log file are gone; migration `RemoveSwaparr` drops `swaparr_settings`, `swaparr_strikes`, `swaparr_removed`, `stats.swaparr_removed` and the `swaparr_enabled` columns. Old History rows with app `swaparr` are kept (shown under All; the app filter no longer accepts `swaparr`) and age out with retention | §5.3, §9, HUNT-09, HIST-01, LOG-01 |
| D-30 | SABnzbd download stats (S32, at the user's request): taken from `mode=server_stats` (all servers combined; SABnzbd's own day/week/month periods), returned as raw bytes and formatted in the UI. Separate endpoint from the queue so the 3 s queue poll doesn't also fetch totals | SAB-07 |
| D-31 | *arr library counts on Home (S33, at the user's request): counted live with `pageSize=1` / the calendar list, not stored. No library size (the Radarr movie list can be many MB). One endpoint for all instances, polled every 60 s apart from the 30 s status poll | STAT-05 |
| D-32 | Scheduling tabs and add modal (S34, at the user's request): a native `<dialog>` opened with `showModal()`; Escape is blocked on `keydown` and `cancel`. Tabs are local state (not in the URL); the page opens on Schedules. Shared `.tabs` / `dialog.modal` styles in `app.css` | SCHED-08, SCHED-10 |
| D-33 | Settings tabs (S35, at the user's request): inactive panels are `hidden`, not unmounted, so unsaved edits on every tab survive switching and are saved together. The tab strip is a shared `components/Tabs.svelte` (arrow keys switch tabs), now also used by Scheduling | UI-04, UI-07 |
| D-34 | App page tabs (S36, at the user's request): tabs per instance rather than per section, since each instance card is long and most setups have one or two. App defaults is a normal card on its own tab (no longer a collapsible `<details>`). Panels are `hidden`, not unmounted (as D-33), so unsaved edits survive switching | UI-02, UI-08 |
| D-35 | UI polish (S38, user gave full design control): minimal dark look kept, tokens added to `:root` (`--radius`, `--control-h`, `--ring`, `--ease`, `--hover`, `--border-strong`). Base button rules are wrapped in `:where()` so tabs, icon, help and link buttons override them without `!important`. Selects use a custom chevron; number spinners are hidden (arrow keys still work); checkboxes and radios are native with `accent-color`. The modal fades and lifts in | UI-05, UI-09 |
| D-36 | User page rework (S40, at the user's request, modelled on Scheduling): the Scheduling add form moved onto the shared `Modal.svelte`. `TwoFactorSetup` gained `autostart` (the User modal starts setup at once) and `oncancel`; the setup wizard still uses it as before | AUTH-04, UI-11, UI-12 |
| D-37 | Home card tabs (S43, at the user's request): the history table moved into `components/HistoryTable.svelte`, shared by the History page and the card tab. `Tabs.svelte` gained a `prefix` prop so several strips on one page keep unique ids. The card History panel is unmounted when closed (it holds no edits), which gives the lazy load and a fresh list on reopen | STAT-06, HIST-04 |
| D-38 | Daily download limit (S50, at the user's request): global, in whole GB, measured by SABnzbd (`server_stats` "day"), not by the *arrs (they don't report bytes). All enabled SABnzbd instances are added up, since the cap is on the connection. It stops searching only; downloads already queued in SABnzbd carry on (pause SABnzbd itself for a hard stop). Fails open: an unreadable SABnzbd never blocks hunting. "Next day" is local midnight in the server time zone; the reached state is kept in memory, so a restart asks SABnzbd once more | LIMIT-01–03 |

### Remaining open questions

None.

## 20. Suggested delivery phases

1. **Core:** SQLite schema + settings, instance loops, Sonarr & Radarr hunts (all modes), per-item state, hourly cap, queue limit, run-now, logs, Login auth + setup wizard, minimal UI (apps + home + logs), Docker.
2. **Breadth:** Lidarr; History; Stats dashboard; Settings page; local-bypass and no-login modes; 2FA.
3. **Ops:** Scheduler, security hardening review (§14.1), OpenAPI.
4. **Later:** Whisparr v2/v3 (D-2), metrics. (Notifications, once here, are §26.)

## 21. Download clients — `SAB`

SABnzbd only, for now; more (history, speed limit, priorities) may follow.

- **SAB-01** Up to 9 SABnzbd instances, each with name (unique), URL (http/https, unique), API key (write-only, SEC-07) and `enabled`. Not part of the hunt engine.
- **SAB-02** Talk to `{url}/api?mode=…&output=json&apikey=…` with the general `ssl_verify` and `api_timeout`, no redirects (SEC-09). Test connection reads the queue (which needs a valid key) and reports the version; errors are friendly and never contain the key.
- **SAB-03** Queue view of the primary instance (SAB-06): overall status (Downloading/Paused/Idle), speed, items, size left, ETA, and per item name, status, progress %, size left, ETA, category. Offline or misconfigured instances show the reason.
- **SAB-04** Pause and resume the whole queue, and one item (by `nzo_id`). Actions are written to the system log.
- **SAB-05** UI: Apps → SABnzbd page with one card per instance holding only its connection settings (no queue, so nothing refreshes while editing), a Primary badge or Make primary, Add (max 9), Remove with confirmation (UI-06).
- **SAB-06** Exactly one instance is primary while any exist: the first added becomes primary, Make primary moves the flag, and deleting the primary promotes the first remaining one by name. A save never changes it. Home shows the primary's queue (SAB-03, SAB-04) in its SABnzbd tab (HOME-03), polled every 3 s; with no SABnzbd configured, nothing is shown.
- **SAB-07** The Home queue card ends with the instance's download totals from SABnzbd's `server_stats`: Today, This week, This month, All time, shown as sizes (1024-based, e.g. `1.1 GB`). Refreshed once a minute; hidden when SABnzbd can't be read.
- **SAB-08** The Home SABnzbd card has Queue and History tabs (as STAT-06). History reads SABnzbd's `mode=history`, newest first, 10 per page with Previous/Next: name, status (Completed, Failed with its reason on hover, or a post-processing step), size, category and how long ago it completed. Loaded when the tab opens, then reloaded every `sabnzbd_history_refresh` seconds while the card is on screen (REFRESH-01).
- **LIB-01** (S63, at the user's request) `GET /api/instances/{id}/series` → the Sonarr instance's series by title `[{id, title, year, status, network, monitored, title_slug, seasons, statistics}]`; `GET /api/instances/{id}/series/{series_id}/episodes` → `[{id, season_number, episode_number, title, air_date_utc, has_file, monitored}]` in season and episode order. 404 for a non-Sonarr instance, 409 with no URL or key, 502 with an ArrErrors message when Sonarr fails.
- **LIB-02** `/sonarr/<id>` is a read-only library page: shows with a filter box, each expanding to its seasons (specials last) and their episodes with aired date and status (Downloaded, Missing, Unaired, Unmonitored). Episodes are fetched when a show is first opened. The Sonarr Home card's icon row links to it.
- **LIB-03** (S64, at the user's request) `GET /api/instances/{id}/movies` → the Radarr instance's movies by title `[{id, title, year, status, studio, monitored, has_file, is_available, size_on_disk, quality}]` (`quality` is the file's quality name). 404 for a non-Radarr instance, 409 with no URL or key, 502 with an ArrErrors message when Radarr fails.
- **LIB-04** `/radarr/<id>` is a read-only library page: a filterable table of movies with year, studio, quality, size and status (Downloaded, Missing, Unreleased, Unmonitored). The Radarr Home card's icon row links to it.
- **LIB-05** (S65, at the user's request) `GET /api/instances/{id}/artists` → the Lidarr instance's artists by name `[{id, artist_name, status, monitored, statistics}]`; `GET /api/instances/{id}/artists/{artist_id}/albums` → `[{id, title, album_type, release_date, monitored, statistics}]` by release date. `statistics` is `{album_count, track_file_count, track_count, total_track_count, size_on_disk}`. 404 for a non-Lidarr instance, 409 with no URL or key, 502 with an ArrErrors message when Lidarr fails.
- **LIB-06** `/lidarr/<id>` is a read-only library page: artists with a filter box, each expanding to its albums with type, release date, tracks on disk and status (Downloaded, Partial, Missing, Unreleased, Unmonitored). Albums are fetched when an artist is first opened. The Lidarr Home card's icon row links to it.
- **LIB-26** (S86, at the user's request) Global search: Ctrl+Space on any signed-in page opens a search dialog centred over a blurred backdrop, its input focused (Ctrl+Space again, Escape or a click on the backdrop closes it). Typing searches every configured Sonarr, Radarr and Lidarr instance (URL and key set): Sonarr shows and episode titles, Radarr movies, Lidarr artists, albums and track titles, one result per match. Ranked by closeness of the title (exact, then prefix, then word start, then anywhere, then every word of the query found in the title or its context: show and SxxEyy, artist, album), closer length first, then shows/movies/artists before albums before episodes/tracks; at most 10. Each result shows an app icon, title, kind, context and instance name; ↑/↓ choose, Enter or a click opens it in RnHuntarr (show page, an episode's season page, movie page, artist page, an album's or track's album page), and an open icon opens it in the *arr in a new tab (an episode opens its show, a track its album). `GET /api/search?q=` → `[{app, instance_id, instance_name, kind, title, subtitle, path, link, score}]`. Each instance's library is read whole (Sonarr `series` and `episode?seriesId=` per show, Radarr `movie`, Lidarr `artist`, `album` and `track?artistId=` per artist) and kept in memory for 10 minutes (a failed read for 1 minute, logged as a Warning); the dialog sends an empty `q` on opening to start those reads. An instance that fails, or takes over 5 s, is left out of that search.
- **LIB-27** (S89, at the user's request) The Sonarr show page has a Delete button. It opens a confirmation modal naming the show and how many episode files (and GB) go with it (Cancel / Delete show and files); confirming calls `DELETE /api/instances/{id}/series/{series_id}`, which sends Sonarr `DELETE series/{id}?deleteFiles=true&addImportListExclusion=false` (the show, its folder and files are removed from disk; no import list exclusion), then returns to the Sonarr library. 204 on success, 404 for a non-Sonarr instance, 502 with the reason when Sonarr fails, which the modal shows.
- **LIB-28** (S90, at the user's request) The Radarr movie page has a Delete button beside its monitored toggle (the action row's file delete, LIB-12, is labelled Delete file). It opens a confirmation modal naming the movie and the size of its file (Cancel / Delete movie and files); confirming calls `DELETE /api/instances/{id}/movies/{movie_id}`, which sends Radarr `DELETE movie/{id}?deleteFiles=true&addImportExclusion=false` (the movie, its folder and files are removed from disk; no import exclusion), then returns to the Radarr library. 204 on success, 404 for a non-Radarr instance, 502 with the reason when Radarr fails, which the modal shows.
- **LIB-29** (at the user's request) The Lidarr album page's track table has **Quality** and **Bitrate** columns, before Size: each downloaded track's Lidarr quality (`FLAC`, `MP3-320`) and bitrate as Lidarr's track file media info gives it (`mediaInfo.audioBitrate`, e.g. `320 kbps`), `—` when Lidarr has none. `GET /api/instances/{id}/albums/{albumId}/tracks` adds `quality` and `bitrate`.
- **LIB-30** (at the user's request) On the Lidarr artists gallery each tile shows, under its album count, the artist's downloaded songs and their size on disk (`140 songs · 4.2 GB`, from Lidarr's artist statistics); nothing when none are downloaded.
- **LIB-31** (at the user's request) The Radarr movies gallery filters by title (search), age rating (Radarr's `certification`: the library's ratings, most common first, plus *Not rated*) and file size (under 2, 2–5, 5–10, 10–20, over 20 GB, or *No file*), together with the unmonitored toggle; *Clear* resets them. The filters are kept while the app is open.
- **LIB-32** (at the user's request) The Radarr movies gallery can be switched to a table (a button beside the calendar): title (linking to the movie), year, rating, quality, size and status (Missing, Unmonitored, Unreleased or Downloaded, plus Encoded). The same search and filters apply. The choice is kept in this browser.
- **LIB-33** (at the user's request) On the Radarr posters a downloaded movie's size is a badge at the poster's bottom right (the Encoded badge moves to the bottom left); the line under the title keeps the year and quality.
- **LIB-34** (at the user's request) Radarr movies can be marked as favourites, saved in RnHuntarr (`favorite_movies`; `PUT`/`DELETE /api/instances/{id}/movies/{movieId}/favorite`, both idempotent), from the movie's page or the table view. A favourite shows a heart on its poster, and the gallery's *Favourites* box shows only favourites (with the other filters). Deleting a movie from RnHuntarr drops its favourite.
- **LIB-35** (at the user's request) The Radarr movie page lists its files in a table: Radarr's file (*Original*, with any encode status) and, once encoded, the encoded copy (*Encoded*), each with its name, quality, resolution, video / audio codecs and size, and its own Download and Delete (asks first); the original also has Encode while video encoding is on for Radarr. The original's details come from Radarr (`movieFile.relativePath`, `size`, `mediaInfo`); the encoded copy's from ffprobe (first video and audio stream). `GET /api/instances/{id}/movies/{movie_id}` adds `files` (`kind` `original`/`encoded`, `name`, `size`, `quality`, `resolution`, `video_codec`, `audio_codec`). No file: one row saying so.
- **LIB-36** (at the user's request) The Lidarr artist page has Next (beside Calendar): it goes to the next artist in the library gallery's order, keeping the gallery's filter and its show-unmonitored choice; hidden on the last artist. The artist list comes from RnHuntarr's cache (CACHE-02).
- **LIB-37** (at the user's request) The Lidarr library page has tabs: **Browser** (the artist gallery, LIB-06), **Monitored** (every monitored album: album, artist, release date, tracks downloaded / total, size and state, filtered and paged, with Search, Pick release and Unmonitor; from `GET /api/instances/{id}/albums`, the whole library's albums with their artist's name, cached as `albums` and invalidated with any artist's albums), **Missing** (the instance's MISS-01 list, as on Home) and, while encoding is on, **Encode candidates** (ENC-18). Reload reloads the open tab.
- **LIB-38** (at the user's request) The Lidarr artist page has **Shuffle** beside Play all: every downloaded track of the artist in a random order, like an artist radio. Each monitored album on the artist page has **Search** beside its monitor toggle.
- **LIB-39** (at the user's request) Lidarr's Missing list (MISS-01) carries each album's `tracks` ("downloaded / total"), shown as a Tracks column.
- **LIB-40** (at the user's request) Above the Lidarr gallery, the library in numbers: artists (and how many are monitored), albums, songs (of the tracks Lidarr knows), missing tracks and size on disk.
- **LIB-41** (at the user's request) Beside the Lidarr gallery an A–Z bar (# for anything else; accents ignored): click or drag along it to jump to the first shown artist with that letter. It is fixed at the screen's vertical centre, so it stays put while the page scrolls; letters with no artist are greyed out. The Sonarr shows gallery has the same bar (one shared component, as LIB-42).
- **LIB-42** (at the user's request) The Radarr library page has tabs: **Browser** (the movie gallery or table, LIB-04/32, with its filters on a row of their own under the tabs, so the page's buttons stay in one row beside the heading) and **Encoded** (a table of every movie with an encoded copy, VENC-05). Both have the A–Z bar (LIB-41). The movie page has **Prev** and **Next** beside Calendar: the previous and next movie in the gallery's order, keeping its filters and the show-unmonitored choice; each is hidden at its end. The movie list comes from RnHuntarr's cache (CACHE-02).
- **LIB-43** (at the user's request) The Radarr table (LIB-32, and the Encoded tab) can show each movie's poster as a thumbnail: a **Posters** switch beside the page's buttons, kept in this browser.
- **LIB-44** (at the user's request) Global search reads each library through RnHuntarr's cache (CACHE-01: the same `series`, `movies`, `artists`, `albums`, `episodes/{show}` and `tracks/artist/{artist}` entries the library pages use, stale ones included), so after a restart or a list change it rebuilds from the database and asks the *arr only for what isn't cached. Each instance's snapshot has two parts: titles (shows, movies, artists, albums) and the slower episodes and tracks, built after the titles. Under the input, chips choose the libraries — All, TV, Movies or Music (`library=sonarr|radarr|lidarr`; anything else is a 400) — and a checkbox **Include episodes and tracks** (only episodes for TV, tracks for Music, absent for Movies; `deep=false` when off) limits the search to titles; both choices are kept in the browser, and changing one searches again and warms the chosen libraries. All the parts share one 5 s wait per search.
- **LIB-45** (at the user's request) Global search results show their poster or cover beside the title (a show's, movie's or artist's poster, an album's cover; an episode shows its show's poster, a track its album's cover), loaded lazily through the cover endpoint, `image` in each hit (null when the *arr has none). Music covers are square, the rest 2:3; a hit with no image, or one that fails to load, shows the app icon. Cover art (LIB-07) is kept on disk under `CONFIG_DIR/covers/<instance>`: the endpoint serves the saved copy without asking the *arr, refetches it after 7 days (serving the saved copy if the *arr is unreachable, CACHE-06), saves only images (SEC-09), and drops an instance's covers with its library cache (CACHE-08/09).
- **LIB-46** (at the user's request) The Lidarr library's Monitored tab (LIB-37): its filter grows with the row (up to 32 rem) beside the album count; every column but the actions sorts on a click of its heading (ascending first, a second click reverses, ▲/▼ and `aria-sort` show it; ties by artist then album; Status by the share of tracks downloaded; default artist A–Z), which goes back to page 1; under the table, beside the pager, **Per page** offers 25, 50 or 100, kept in the browser.
- **LIB-47** (at the user's request) The Lidarr library has a **Recently added** tab after Browser: every album in the library, newest added to Lidarr first (Lidarr's `added`, given as `added` by `GET /api/instances/{id}/albums`), in the Monitored tab's table with an **Added** column; it sorts, filters and pages the same way, with its own page size. Unmonitor shows only for monitored albums. It bumps the cache shape (CACHE-08) so cached albums are read again with it.
- **PLAY-01** (at the user's request) The Lidarr album page plays downloaded tracks: each has a Play/Pause button, and a player bar (sticky at the bottom: the track, artist and album, the browser's audio controls) plays it, then the album's next downloaded track. `GET /api/instances/{id}/trackfiles/{file_id}/stream` asks Lidarr for the track file's path (`trackfile/{id}`; the tracks list now carries `track_file_id`) and serves that file from disk with HTTP ranges (seeking). Only audio files (mp3, flac, m4a, aac, ogg, oga, opus, wav) are served, with their audio type; anything else is a 415, a path RnHuntarr can't see a 404 saying to mount the music folder at the path Lidarr uses (read-only, e.g. `/music`), which the player shows. The path always comes from Lidarr, never from the request.
- **PLAY-02** (at the user's request) The player is app-wide: it sits in the layout, shown while its queue has tracks, so navigating doesn't stop the music. It shows the cover, track, artist and album (a link to the album page), previous / play-pause / next, the browser's audio controls and a queue button; the queue opens in a modal and lists the tracks (the current one bold) with play-from-here, move up/down and remove, and Clear queue. On the album page Play on a track queues the album's downloaded tracks from that one on (on the playing track it pauses / resumes), + adds the track to the end of the queue, and the head has Play (the album) and Queue (add the album). The queue, the current track and its position are saved in this browser (`rn-huntarr.player`), so a reload brings them back, paused. **PLAY-05** (at the user's request) The player is the first card of every page, above the page's own heading and content (on the dashboard, above the SABnzbd queue). **PLAY-07** (at the user's request) It sticks to the top of the window as the page scrolls (on phones, just below the top bar). **PLAY-08** (at the user's request) On phones (600 px and narrower) it's compact, two rows: the track and artist – album with previous / play-pause / next / queue, then a slim seek bar (elapsed and total time) with like and download. The cover, the browser's audio controls and the Liked songs link (in the menu) are left out. **PLAY-09** (at the user's request) Keyboard media keys and the system's media controls drive the player through the browser's Media Session: play, pause, previous and next track (in the queue), and seeking; the system shows the track, artist, album and cover. **PLAY-10** (at the user's request) The player links to the playing track's Lidarr library browser (`/lidarr/{id}`); on phones it's left out like Liked songs (the menu has both), to keep room for the seek bar. **PLAY-11** (at the user's request; for discovering music) Continuous play: while it's on, a queue down to its last song gets a random downloaded song added (`shuffle?count=1`, from the Lidarr instance it was started for), so the music never runs out and Next always has a song; songs queued by hand still play first. It's started from the Lidarr library page (Continuous play: a random song now, replacing the queue) or the player's toggle (highlighted while on), turned off with the toggle, and is saved with the queue; clearing the queue turns it off. A failed pick shows the error; it is tried again when the queue changes or the toggle is turned on again. **PLAY-12** (at the user's request) The Liked songs page has Continuous play too: the same, but each random song is a playable liked song (one not already in the queue when there is one). The player's toggle, turned on, picks from the playing song's Lidarr instance. Fix: the seek time is read from the audio element, never bound to it, so a new song (Next, or the next after one ends) starts at 0 instead of where the last one was. **PLAY-06** (at the user's request) A song that plays to the end leaves the queue and the next one plays (skipping with Next, or jumping to another song, keeps it). After the last, songs skipped past stay in the queue, paused at the first; an empty queue closes the player. **PLAY-13** (at the user's request) The player has a close button (×, last of its controls, on phones too): it stops the music and clears the queue (and continuous play), so the player is hidden until a song is played or queued again. **PLAY-14** (at the user's request; the bar had grown cramped) The player draws its own controls; the browser's audio controls are gone (the element only plays). On desktop it's one card in three zones: the cover, track and artist – album (a link) with like and dislike; previous, a round accent play/pause and next above a seek bar with elapsed and total time; then volume (mute and a slider, remembered in this browser as `rn-huntarr.volume`), queue, continuous play, download, the library and My songs links, and close. Below 1100 px the volume slider and the two links are left out. On phones (600 px and narrower; replaces PLAY-08's two rows) a mini player is docked at the bottom of the screen, a progress line along its top edge, with the cover, track and artist, play/pause and next; tapping the song opens the full card over the page: the cover large, the track with like and dislike, the seek bar, big previous / play-pause / next, then queue, continuous play, download, library and My songs, with minimise and close at the top. Going to another page minimises it.
- **PLAY-15** (at the user's request) On desktop, where the browser has Document Picture-in-Picture (Chrome, Edge), the player has **Pop out**: a small window that floats above other windows, with the cover, title, artist, like, previous, play/pause, next, dislike and the seek bar. It shares the player's state, and the music keeps playing in the RnHuntarr tab. The button closes it again; it also closes when the player does. Elsewhere the button is hidden. The mini player's page styles (no scrolling, full height) apply only to the pop-out window's page, never the main window's.
- **PLAY-03** (at the user's request) The Lidarr artist page has Play all and Queue all (shown when the artist has downloaded tracks): they fetch `GET /api/instances/{id}/artists/{artist_id}/tracks` (Lidarr's `track?artistId=`, only tracks with a file, by album, disc and number, each with `album_id` and `track_file_id`), order them by the page's album list (oldest release first) and replace the queue and play, or add them to its end. The fetch happens on click; Play all shows a spinner meanwhile.
- **PLAY-04** (at the user's request) The Lidarr library page has Shuffle with a song count (1–200, default 25, remembered in this browser; shown when any artist has downloaded tracks). It adds that many random downloaded tracks from random artists to the end of the queue (an empty queue starts playing) via `GET /api/instances/{id}/shuffle?count=N`: artists with track files are drawn in a shuffled cycle (each once before any twice), then distinct random tracks from each (Lidarr's `track?artistId=` and `album?artistId=`, a few artists at a time), and the result is shuffled. A small library can give fewer than asked.
- **LIKE-01** (at the user's request; for later features) A heart likes / unlikes a Lidarr track: in the player bar (the current track) and on each downloaded track of an album page. Likes are saved in RnHuntarr (`liked_tracks`: instance, Lidarr track id, which survives a file upgrade, artist and album ids, and a snapshot of the title, artist and album names, with the time liked), so every browser shares them. `GET /api/likes` lists them newest first (hiding deleted instances'), `PUT /api/instances/{id}/likes/{track_id}` (body `title`, `artist`, `album`, `artist_id`, `album_id`; Lidarr instances only, idempotent) likes, `DELETE` unlikes. Queue items carry the track, artist and album ids; ones saved before this have no heart.
- **LIKE-02** (at the user's request) A Liked songs playlist page (`/liked`), opened from the sidebar, the player bar and the Lidarr library page: every liked song, newest first, with artist and album links and the date liked, a play / pause button and a heart (unlike) per song, and Play, Shuffle (random order) and Queue for the whole list. Play on a song plays the list from that song on. `GET /api/likes/tracks` gives each like with its current track file and album cover from Lidarr (`track?trackIds=` and `album?albumIds=`, in batches of 100, per instance); a song with no file, or whose Lidarr didn't answer, is listed as Can't play (track file id 0), and that instance's error is listed above.
- **QUEUE-01** (at the user's request) Saved queues: named play queues kept in RnHuntarr (`saved_queues`: name, the songs in order as JSON, each a Lidarr instance, track, artist and album id with a snapshot of the names, and when created / updated), so every browser has them. The Saved queues page (`/queues`, from the sidebar, the Lidarr library page and the player's queue window) saves the current queue under a new name (songs from a queue saved in the browser before likes have no track id and are left out, with a note), and lists the saved ones (name, songs, updated) with Play (replaces the queue), Queue (adds to it), Edit, Replace with the current queue (confirmed) and Delete (confirmed). The edit page (`/queues/{id}`) renames the queue, reorders and removes songs, adds the current queue's songs, and plays from a song, all saved with Save changes (Discard reloads; leaving with unsaved changes asks first); it also has Play, Shuffle, Queue and Delete queue. Songs are resolved like Liked songs (LIKE-02): Can't play when there's no file or Lidarr didn't answer. API: `GET /api/saved-queues`, `POST` (`name`, `tracks`), `GET /api/saved-queues/{id}` (resolved `tracks`, `errors`), `PUT` (the whole name and songs), `DELETE`. Names are 1–100 characters and unique (ignoring case); a queue holds at most 2000 songs, each a track of a Lidarr instance.
- **LIKE-03** (at the user's request) A thumbs down in the player bar dislikes the current song: it leaves the queue and the next song plays (as when a song finishes, PLAY-06). Dislikes are saved like likes (`disliked_tracks`, the same fields, with the time disliked); a track is liked or disliked, never both (disliking unlikes, liking undoes a dislike). Shuffle and continuous play (PLAY-04, PLAY-11) never pick a disliked song, and a saved queue's Shuffle leaves them out. `GET /api/dislikes` lists them newest first (hiding deleted instances'), `PUT /api/instances/{id}/dislikes/{track_id}` (body as a like; Lidarr instances only, idempotent) dislikes, `DELETE` removes the dislike.
- **LIKE-04** (at the user's request) The sidebar's Liked songs and Saved queues become one My Songs item, a page with three tabs, each its own path: Liked Songs (`/liked`, LIKE-02), Disliked Songs (`/disliked`: title, artist and album links, the date disliked and Remove, which takes the dislike off; from the saved snapshot, no Lidarr call) and Playlists (`/queues`, the saved queues of QUEUE-01).
- **DL-01** (at the user's request) Each downloaded track on a Lidarr album page has a Download button: `GET /api/instances/{id}/trackfiles/{file_id}/stream?download=true` sends the file (as PLAY-01 finds it) as an attachment under its own file name; the player bar has one for the current track too. **DL-02** The album head has Download (shown when the album has downloaded tracks): `GET /api/instances/{id}/albums/{album_id}/download` sends the album's audio track files (`trackfile?albumId=`) as one zip, `Artist - Album.zip` (characters file systems refuse become `_`), streamed as it is built and stored uncompressed; entries keep their folders below the album's (`CD2/01 …`). No downloaded tracks, or a file RnHuntarr can't see → 404 with a message, before anything is sent.
- **DISC-01** (S91, at the user's request) The Radarr Home card has a Discover tab (Radarr only): `GET /api/instances/{id}/discover` reads Radarr's Discover list (`importlist/movie?includeRecommendations=true&includeTrending=true&includePopular=true`: its import lists plus TMDB recommendations, trending and popular), drops movies already in Radarr or excluded, and returns `{movies: [{tmdb_id, title, year, overview, genres, recommended, trending, popular, link}], profiles: [{id, name}], root_folders: [path]}`. The tab lists them searchable, 10 a page, each linked to TMDB, with a quality profile select (and a root folder select when Radarr has more than one), remembered in the browser per instance.
- **DISC-02** (S91) Download: `POST /api/instances/{id}/discover/{tmdb_id}/add` `{quality_profile_id, root_folder?}` looks the movie up in Radarr (`movie/lookup/tmdb`) and posts it to `movie` with that profile, the folder (Radarr's first when none is given), monitored, minimum availability released and `addOptions {searchForMovie: true, monitor: movieOnly}`. 400 without a profile or with a folder Radarr doesn't have; the row leaves the list on success.
- **DISC-03** (S91) Ignore: `POST /api/instances/{id}/discover/{tmdb_id}/ignore` adds a Radarr import list exclusion (`exclusions` `{tmdbId, movieTitle, movieYear}`), so Discover and the import lists skip it; undo it in Radarr's exclusion settings. No confirmation (it is undoable); the row leaves the list.
- **LDISC-01** (at the user's request) The Lidarr card has a Discover tab too, fed by ListenBrainz (no key; Last.fm, the first source, now wants a paid Pro account for its API): `GET /api/instances/{id}/artist-discover` asks ListenBrainz Labs' `similar-artists` (one call per artist, by MusicBrainz id, the algorithm its own site uses) for the 10 artists most recently added to Lidarr that have a MusicBrainz id, scales each answer's scores to its best (1), keeps the top 20, drops the artists in Lidarr or in its import list exclusions, merges them by MusicBrainz id (`score` = the sum, `similar_to` = the seeds that found it) and sorts best first; plus the quality profiles and root folders. Each row has MusicBrainz's disambiguation (`comment`, e.g. "US grunge band") and links to the artist on MusicBrainz. One seed failing is skipped; all failing is a 502.
- **LDISC-02** (at the user's request) Download: `POST /api/instances/{id}/artist-discover/{mbid}/add` `{quality_profile_id, root_folder?}` looks the artist up in Lidarr (`artist/lookup?term=lidarr:{mbid}`; 404 when Lidarr doesn't know it) and posts it to `artist` with that quality profile, the root folder's default metadata profile (else Lidarr's first), monitored, `addOptions {monitor: all, searchForMissingAlbums: true}`. 400 as DISC-02.
- **LDISC-03** (at the user's request) Ignore: `POST /api/instances/{id}/artist-discover/{mbid}/ignore` adds a Lidarr import list exclusion (`importlistexclusion` `{foreignId, artistName}`).
- **LDISC-04** (at the user's request) Each Discover artist has a picture: `GET /api/instances/{id}/artist-discover/{mbid}/image` looks the artist up in Lidarr, as LDISC-02, and serves its poster (the image's `remoteUrl`, https only, at most 10 MB, sent no API key) through the cover cache (LIB-45). 404 when Lidarr has none; the row then shows an empty tile.
- **SDISC-01** (at the user's request) The Sonarr card has a Discover tab too, fed by TMDB (Sonarr has no suggestions list of its own): `GET /api/instances/{id}/series-discover` asks TMDB for its TV recommendations (`tv/{id}/recommendations`, first page) for the 10 shows most recently added to Sonarr that have a TMDB id, drops the shows already in Sonarr (by TMDB id) and in its import list exclusions (by title: those carry TVDB ids only), merges them by TMDB id and sorts those more seeds recommend first, then by TMDB's rank. Each `show` has its year, overview, genres (TMDB's TV genre names), `similar_to`, a TMDB link and poster as DISC-04; plus the quality profiles and root folders. Needs a TMDB API key (Settings → Discover; `tmdb_api_key`, write-only like an *arr key: `has_tmdb_api_key` is read back, absent or null keeps it, "" clears it): a v3 key goes in the query, a v4 read access token (`eyJ…`) in the Authorization header. Without one the answer is `configured: false`; one seed failing is skipped, all failing is a 502 with TMDB's own message. The tab is the Radarr one (DISC-01) with Sonarr's words.
- **SDISC-02** (at the user's request) Download: `POST /api/instances/{id}/series-discover/{tmdb_id}/add` `{quality_profile_id, root_folder?}` gets the show's TVDB id from TMDB (`tv/{id}/external_ids`; 404 when TMDB has none), looks it up in Sonarr (`series/lookup?term=tvdb:{id}`) and posts it to `series` with that profile and folder (Sonarr's first when none is given), monitored, season folders, `addOptions {monitor: all, searchForMissingEpisodes: true}`. 400 as DISC-02; 409 without a TMDB key.
- **SDISC-03** (at the user's request) Ignore: `POST /api/instances/{id}/series-discover/{tmdb_id}/ignore` adds a Sonarr import list exclusion (`importlistexclusion` `{tvdbId, title}`).
- **DISC-04** (at the user's request) Each Discover row shows the movie's TMDB poster thumbnail (`poster`: Radarr's poster `remoteUrl` rewritten to TMDB's `w92` size; null unless it is an `image.tmdb.org` URL, the one outside image host the CSP allows) and its overview, clamped to two lines (the full text on hover).
- **LIB-25** (S85, at the user's request) Every library page links to its instance's calendar (LIB-22/23/24) with the calendar icon: the galleries beside their filter (shown while the gallery loads or fails too), and the show, season, movie, artist and album pages at the right of their breadcrumbs.
- **LIB-24** (S84, at the user's request) The Lidarr library has the same calendar (LIB-22) at `/lidarr/<id>/calendar`, opened from a calendar icon beside the artists filter. Each album appears on its release date (a calendar date, as for Radarr) as the artist's name over the album title, edged by the album page's status (LIB-07: green downloaded, amber partial, grey unmonitored or unreleased, red missing); the tooltip adds the album type and status; each links to the album page. `GET /api/instances/{id}/calendar` serves Lidarr instances too (404 only for Readarr) → Lidarr `calendar?start=&end=&unmonitored=true&includeArtist=true` on its v1 API, returned as `{id, artist_id, artist_name, title, album_type, release_date, monitored, statistics}` by release date, then artist and title.
- **LIB-23** (S83, at the user's request) The Radarr library has the same calendar (LIB-22) at `/radarr/<id>/calendar`, opened from a calendar icon beside the movies filter. A movie appears on each of its release dates in the month, marked In cinemas, Digital or Physical; Radarr's dates are calendar dates, so they fall on that date whatever the browser's time zone. Status edge: green downloaded, grey unmonitored, grey unreleased (date still ahead, or Radarr not yet counting the movie available), otherwise red missing; the tooltip adds the year, release type and status; each links to the movie page. `GET /api/instances/{id}/calendar` now serves Radarr instances too (404 for others) → Radarr `calendar?start=&end=&unmonitored=true`, returned as `{id, title, year, in_cinemas, digital_release, physical_release, has_file, monitored, is_available}` by title. Both calendars ask for a day either side of the grid so dates at its edges are not lost.
- **LIB-22** (S82, at the user's request) The Sonarr library has a calendar at `/sonarr/<id>/calendar`, opened from a calendar icon beside the shows filter. It shows one month as Monday-first weeks in the browser's time zone (with the neighbouring months' days that fill the first and last week), today highlighted, with previous / Today / next buttons; the month is kept while the app is open. Each day lists the episodes airing then: show title, `SxxEyy` and air time, edged by status as on the season page (green downloaded, red missing, grey unaired or unmonitored), with a tooltip adding the episode title and status, and linking to the episode's season page. The Show unmonitored setting (LIB-10) applies to episodes. On narrow screens it becomes an agenda of only the days with episodes. `GET /api/instances/{id}/calendar?start=&end=` (ISO instants; 400 without both, or when end is not after start or more than 62 days later) → Sonarr `calendar?start=&end=&unmonitored=true&includeSeries=true`, returned as `{id, series_id, series_title, season_number, episode_number, title, air_date_utc, has_file, monitored}` in air order; other status codes as LIB-11.
- **LIB-21** (S81, at the user's request) The Lidarr album page has the same interactive search (LIB-17/19/20), as an icon after its search icon: `GET /api/instances/{id}/albums/{album_id}/releases` → Lidarr `release?albumId=`, the same sortable release modal (titled with the artist and album), and the same grab, which now also serves Lidarr instances (`POST release` on Lidarr's v1 API). A missing custom format score shows as 0.
- **LIB-20** (S80, at the user's request) Every column heading in the release modal (LIB-17/19) sorts the list: numbers (size, peers, score) start biggest first, text (release, indexer) A–Z, age newest first; a second click reverses and a third returns to the *arr's order (also the order on opening). Quality sorts by the *arr's own ranking (`quality_weight`, passed through from `qualityWeight`), peers by seeders. The headings stay visible while the list scrolls.
- **LIB-19** (S79, at the user's request) The Radarr movie page has the same interactive search as an episode (LIB-17), as an icon after its search icon: `GET /api/instances/{id}/movies/{movie_id}/releases` → Radarr `release?movieId=`, the same release modal, and the same grab, `POST /api/instances/{id}/releases`, which now serves Sonarr and Radarr instances (404 for others; the 409 message names the app).
- **LIB-18** (S78, at the user's request) Each show's poster in the Sonarr gallery has a small "N seasons" badge in its bottom-right corner, counted from the show's seasons without specials (season 0); none when there are no regular seasons. No API change: the series list already carries `seasons`.
- **LIB-17** (S77, at the user's request) Each episode row on the Sonarr season page has an interactive-search icon (after search, LIB-11). It opens a wide modal that runs `GET /api/instances/{id}/episodes/{episode_id}/releases` → Sonarr `release?episodeId=` (a live indexer search; it can take up to the API timeout) and lists the releases in Sonarr's order: title, indexer, quality, size, age, seeders / leechers (torrents), custom format score, and a red Rejected badge whose tooltip lists Sonarr's reasons. Each row has a download icon → `POST /api/instances/{id}/releases {guid, indexer_id}` → Sonarr `POST release` with that guid and indexer; rejected releases can be downloaded too (the icon's tooltip says why Sonarr rejected it). On success the modal closes and the page says what was sent. 400 without a guid or indexer id; 409 "Sonarr no longer has this release; search again." when Sonarr answers 404 (it keeps search results for 30 minutes); otherwise LIB-11's status codes. Manual: not capped, not in History.
- **LIB-16** (S76, at the user's request) Each downloaded movie's tile in the Radarr gallery shows its file quality and size under the title (`1999 · Bluray-1080p · 8.2 GB`), as the movie page already does; tiles without a file show the year only. No API change: the movies list already carries `quality` and `size_on_disk`.
- **LIB-15** (S74, at the user's request) The Sonarr season page has a row of links to every season of the show (specials last, the current one highlighted) under its header, so another season is one click away. Not shown for a show with one season.
- **LIB-14** (S73, at the user's request) The Sonarr season table has a File column with each downloaded episode's quality and size (`WEBDL-1080p · 1.4 GB`), blank without a file. `GET …/series/{series_id}/episodes` also reads `episodefile?seriesId=` and adds `quality` (name) and `size` (bytes) to each episode that has a file, matched on `episodeFileId`.
- **LIB-13** (S72, at the user's request) The Lidarr album page has the same actions as a movie (LIB-12), as plain icons below the track count, beside its Monitored checkbox (LIB-08): search → `POST /api/instances/{id}/albums/{album_id}/search` → Lidarr command `AlbumSearch` for that album (manual: not capped, not in History); delete (only while any track has a file) → a confirmation modal naming the artist, album and track count (Cancel / Delete) → `DELETE …/albums/{album_id}/files`, which reads the album's track files from Lidarr (`trackfile?albumId=`) and deletes each `trackfile/{id}` (404 when there are none); the album stays, and the page reloads. Same status codes as LIB-11.
- **LIB-12** (S71, at the user's request) The Radarr movie page has the same actions as an episode (LIB-11), beside its Monitored checkbox (LIB-08): a search button → `POST /api/instances/{id}/movies/{movie_id}/search` → Radarr command `MoviesSearch` for that movie (manual: not capped, not in History), and a delete button (only when the movie has a file) → a confirmation modal naming the movie (Cancel / Delete) → `DELETE …/movies/{movie_id}/file`, which reads the movie from Radarr and deletes its `moviefile/{movieFile.id}` (404 when it has none); the movie stays, and the page reloads. Same status codes as LIB-11.
- **LIB-11** (S70, at the user's request) Each episode row on the Sonarr season page has three plain icons with tooltips (no button borders, to keep rows compact; the same style for the movie actions of LIB-12): a bookmark (filled while monitored) that toggles monitoring, a search icon and a delete icon. Monitored: `PUT /api/instances/{id}/episodes/{episode_id}/monitored` `{"monitored": bool}` → Sonarr `PUT episode/monitor` `{episodeIds: [id], monitored}` (400 without the value). Search: `POST …/episodes/{episode_id}/search` → Sonarr command `EpisodeSearch` for that episode; a manual search, so not counted against the hourly cap (CAP) and not written to History; the page says it started. Delete (only when the episode has a file): a confirmation modal naming the show and episode (Cancel / Delete), then `DELETE …/episodes/{episode_id}/file`, which reads the episode from Sonarr and deletes its `episodefile/{episodeFileId}` (404 when it has no file); the episode itself stays, and the table reloads. All return 204, 404 for a non-Sonarr instance, 409 without URL or key, 502 with the reason when Sonarr fails.
- **LIB-10** (S69, at the user's request) A Show unmonitored checkbox on every library gallery (shows, seasons, movies, artists, albums) hides unmonitored items when cleared. It is one setting for all galleries and instances, kept in the browser (on by default). The count line says `<shown> of <total>` while items are hidden or filtered.
- **LIB-09** (S68, at the user's request) Each library detail page has an open button beside its title that opens the item in the *arr's own UI in a new tab: show and season pages → `<url>/series/<titleSlug>` (Sonarr has no page per season), movie → `<url>/movie/<titleSlug>`, artist → `<url>/artist/<foreignArtistId>`, album → `<url>/album/<foreignAlbumId>`, where `<url>` is the instance URL. The series, movie and artist detail records and the album list items carry it as `link` (null, and no button, when the *arr gives no slug or id).
- **LIB-08** (S67, at the user's request) The library detail pages have a Monitored checkbox: Sonarr show and season, Radarr movie, Lidarr artist and album. Changing it calls `PUT /api/instances/{id}/…/monitored` with `{"monitored": bool}` (400 without it), which reads the item from the *arr (`series/{id}`, `movie/{id}`, `artist/{id}`, `album/{id}`), sets `monitored` on it (for a season, on that entry of the series' `seasons`; 404 if there is none) and puts it back unchanged otherwise. 204 on success, 409 without URL or key, 502 with the reason when the *arr fails, which the page shows beside the checkbox (the box goes back). A show or artist toggle changes only that item's flag, as in the *arr's own UI. Each instance card on the app settings page has a Browse library link to `/<app>/<id>` once the instance has a saved URL and API key.
- **LIB-07** (S66, at the user's request) The library pages are cover-art galleries you click through, replacing the lists of LIB-02/04/06; each top-level gallery keeps its filter box, and the filter survives opening an item and coming back. Sonarr: shows → `/sonarr/<id>/<series_id>` (poster, details, overview, seasons gallery) → `/sonarr/<id>/<series_id>/<season>` (episode table). Radarr: movies → `/radarr/<id>/<movie_id>` (poster, year, studio, runtime, quality, size, status, overview). Lidarr: artists → `/lidarr/<id>/<artist_id>` (details, albums gallery) → `/lidarr/<id>/<artist_id>/<album_id>` (track table). Tiles show the title, a sub-line, a downloaded bar where there are counts, and a status badge where it isn't the usual one. Extra endpoints: `GET …/series/{series_id}`, `…/movies/{movie_id}`, `…/artists/{artist_id}`, `…/albums/{album_id}/tracks`; the list and item records carry `images` (`{cover_type, url}`) and `overview`. `GET /api/instances/{id}/cover/{path}` proxies the cover named by the *arr's `MediaCover/{path}` image URL (the CSP allows same-origin images only, and the *arr wants its key), read through the API's `mediacover` route (Sonarr/Radarr `mediacover/<n>/<name>`, Lidarr `mediacover/artist|album/<n>/<name>`), since the `/MediaCover` web path redirects to the *arr's login page when its authentication is on: `path` must be `[Albums/|Artists/]<n>/<name>.jpg|jpeg|png`, with `Albums/` for Lidarr only (else 404 without asking the *arr), the 500 px copy is tried first and then the original, only `image/*` responses are passed on (else 404), and the browser may keep it a day.
- **SAB-10** (S62) The History tab shows the entry count in a pill while SABnzbd has any history. It is read with the stats (once a minute) and refreshed whenever the tab loads a page or an entry is deleted.
- **SAB-09** (S58, at the user's request) Each History row has a delete button. It opens a confirmation modal naming the entry (Cancel / Delete); Delete calls `DELETE /api/sabnzbd/instances/{id}/history/{item_id}`, which sends SABnzbd `mode=history&name=delete&value=<nzo_id>` (the entry only; downloaded files are kept), then the page reloads (one page back if it was the last entry on a later page). 204 on success, 409 when the instance is disabled or has no URL or key, 502 with the reason when SABnzbd fails, which the modal shows.
- **SAB-11** (S88, at the user's request) A Categories tab on the Home SABnzbd card lists SABnzbd's own categories (name, folder, priority, processing; "*" shown as Default, first) and adds, edits and removes them in modals. `GET /api/sabnzbd/instances/{id}/category-settings` reads `mode=get_config&section=categories`; `PUT …/category-settings/{name}` with `{dir, pp, priority}` sends `mode=set_config&section=categories&keyword=<name>` (creates or updates; names are lowercased, 1–100 characters, no commas; pp "" or 0–3, priority -100, -2..2); `DELETE …/category-settings/{name}` sends `mode=del_config` and is refused (400) for "*". A name can't be changed. 204 on success, 409 when the instance is disabled or has no URL or key, 502 with the reason when SABnzbd fails (e.g. its configuration is locked).
- **SAB-12** (S92, at the user's request) The SABnzbd queue tab shows the labels SABnzbd puts on each job (`labels` on a queue slot, returned as `labels: [string]`) as badges beside its status: ENCRYPTED, TOO LARGE, INCOMPLETE, UNWANTED and FILTERED in red, others (DUPLICATE, PROPAGATING…) in amber, with a tooltip explaining the common ones. Each row has a Delete button: a confirmation modal naming the job and how much it has downloaded (Cancel / Delete), then `DELETE /api/sabnzbd/instances/{id}/queue/{item_id}`, which sends SABnzbd `mode=queue&name=delete&value={id}&del_files=1` (the job and its partial files are removed). 204, 404 for an unknown instance, 409 when disabled or not configured, 502 with the reason when SABnzbd refuses.
- **SAB-13** (at the user's request) A Servers tab on the Home SABnzbd card shows each news server from SABnzbd's `server_stats`: its totals (all time, today, this week, this month, the chosen range), the share of requested articles it had over the range, and a graph of its downloads per day. The range (7 days, 30 days, 90 days or 1 year) is remembered in the browser.
- **SAB-14** (at the user's request) The Home SABnzbd queue reorders: a row drags to a new place, and each row's Top and Bottom buttons do the same from the keyboard and on phones (SABnzbd's `switch`). A Sort queue menu sorts SABnzbd's whole queue by age, name, size or what is left, either way (`queue&name=sort`). The list moves at once and the next read confirms it.
- **SAB-15** (at the user's request) The Home SABnzbd card has a download speed graph under its header, on every tab: the last 5 minutes, newest on the right, with the peak, and the speed at any moment on hover. The server keeps the history in memory (`speeds: [{at, kb}]` on the queue read), so switching tabs or pages, reloading or another browser doesn't break it: the card's own reads fill it, and while no card reads, the server reads on at nearly the same pace (`sabnzbd_queue_refresh` plus 1–2 s) until 30 minutes after the last one, then stops and forgets (OPS-04). Paused counts as 0; the line breaks where SABnzbd couldn't be read. Hidden while SABnzbd is offline.
- **SAB-16** (at the user's request) The Home SABnzbd queue is paged: 10 (default), 20 or 50 per page, the choice kept in the browser, with the pager shown once the queue has more than 10 downloads. The server reads only that page (`GET …/queue?page=&page_size=`, default 20, at most 1000; SABnzbd's `start` and `limit`). Totals, Sort, Top and Bottom still cover the whole queue; a drag moves within the page. If the queue shrinks past the page shown, its last page is shown.
- **SAB-17** (at the user's request) The Queue tab of the Home SABnzbd card has a Refresh every menu: 1, 2, 3, 5, 10, 30 or 60 s. It saves `sabnzbd_queue_refresh`, the same setting as the SABnzbd page's Refresh section (REFRESH-01), whose other values also show in the menu, and applies at once.
- **PSRCH-07** (S93, at the user's request) The Prowlarr search's category list (`GET /api/prowlarr/categories`) adds, after Prowlarr's standard Newznab categories, each enabled usenet indexer's own categories (Prowlarr ids 100000 and up, from `capabilities.categories` on `GET indexer`), such as an indexer's Emulation category, which the standard list doesn't have. Each is named after its indexer(s), e.g. `Emulation (NZBgeek)`; an id two indexers share is listed once, naming both. Searching with one narrows to that indexer category as with a standard one.
- **PSRCH-08** (S94, at the user's request) Each Prowlarr search result shows its category in a sortable Category column: from the release's `categories`, a standard sub-category (Movies/HD) first, then a standard parent (Movies), then the indexer's own category (100000+, e.g. Emulation); — when it has none. Returned as `category` on each result.
- **PSRCH-09** (S95, at the user's request) A result's category is a link (results also carry `category_id`): clicking it sets the search's category filter to that category (the filter's entry with the same id, so an indexer's own category picks e.g. `Emulation (NZBgeek)`) and runs the current search again. Not a link when it is already the filter, or when the filter has no such entry.
- **PSRCH-10** (S96, at the user's request) Each row on the Prowlarr search's Sent tab has a delete button: `DELETE /api/prowlarr/sent/{id}` (`/sent` rows now carry `id`) removes the record only (nothing changes in SABnzbd), so later searches stop marking that title as sent unless it was sent again. 204, or 404 for an unknown id. No confirmation. The search History tab's row buttons are compact (1.6rem; 40 px on touch screens, MOB-07), like the Missing and Upgrades tabs.
- **PSRCH-11** (at the user's request) Each missing track on the Lidarr album page has a search icon (shown when Prowlarr and a primary SABnzbd are set up), since Lidarr itself only searches for whole albums. It opens the Prowlarr search (PSRCH-01..10) in a modal and runs it at once for the artist and track title (without a trailing bracketed part), in the Audio category; a result is sent to SABnzbd as usual. The modal keeps its SABnzbd category apart from the main search's: the first time it is one named like music, Lidarr or audio, if SABnzbd has one. Search history is shared.
- **REFRESH-01** How often the UI reloads each app's data is a general setting, in seconds, edited in a Refresh section on each app's page: per *arr (Sonarr, Radarr, Lidarr) status 30, library counts 60, download queue 30; SABnzbd queue 3, download totals 15, history 30; Prowlarr status 30, Sent list 30; Profilarr status 30. 5–3600 (SABnzbd queue 1–3600). Home loads every *arr's status, and every *arr's library counts, in one call, so it uses the shortest interval of the three apps. A saved change applies from the next reload.

## 22. Encoding — `ENC`

(at the user's request) Re-encoding Lidarr track files to a format the user picks, so they can manage their library as they see fit.
Every option is off until the user turns it on.

- **ENC-01** ffmpeg and ffprobe (in the Docker image from Ubuntu's `ffmpeg` package; elsewhere `FFMPEG_PATH`/`FFPROBE_PATH` or `PATH`) do the work. General settings (Settings → **Encoding** tab, UI-07): `encoding_enabled` (off), `encoding_format` (`flac`, `mp3`, `aac` (.m4a), `opus`, `vorbis` (.ogg); default `mp3`), `encoding_quality` (a preset of that format: FLAC level 8/5; MP3 VBR V0, CBR 320/256/192; AAC 256/192 kbps; Opus 192/160/128 kbps; Vorbis q8/q7/q6; the first is the default and the one a new format starts at), `encoding_backup` (off), `encoding_auto` (off). A quality that isn't one of the format's is a 400. `GET /api/encoding/status` gives the formats and their presets, the ffmpeg version (null when it isn't installed, which the tab warns about) and whether the backup folder is writable. The tab says the music folder must be mounted **read-write** at the path Lidarr uses, and warns that a quality profile that doesn't accept the target format makes Lidarr (and the upgrade hunt) download the album again: RnHuntarr changes nothing in Lidarr for that.
- **ENC-02** With encoding on, the Lidarr album page has **Encode**: `POST /api/instances/{id}/albums/{album_id}/encode` queues the album's track files (`trackfile?albumId=`) with the current format and quality (`encode_jobs`). Only files that may be lossless by extension (flac, m4a, wav, aif/aiff, ape, wv, tta) and aren't plainly the target already are queued; files already queued, the encoder's own output and files skipped for this format are left out. With encoding off it is a 409.
- **ENC-03** One file at a time, oldest first: ffprobe reads the first audio stream's codec. A lossy source (mp3, aac, opus, …) or one already in the target codec is **skipped** with the reason (only lossless sources are encoded). ffmpeg encodes the first audio stream, with the tags (ffmpeg's MP4 muxer drops custom ones such as MusicBrainz IDs from AAC) and, for FLAC/MP3/AAC, the first cover picture, to a hidden temp file beside the original (`.<name>.rnh-encoding.<ext>`), given the original's file mode. Only when that succeeded is the original moved to the backup (ENC-04) or deleted, and the temp file renamed to the original's name with the new extension (replacing it when the name is the same, e.g. ALAC → AAC). A failure leaves the original untouched and the job **failed** with ffmpeg's last error line; when RnHuntarr can't create the temp file the reason names the folder and RnHuntarr's uid/gid (match `PUID`/`PGID` to the folder's owner); an output name that already exists fails too. When an album has nothing left queued (or the queue is paused), Lidarr is asked to rescan the folders of its encoded files (`RescanFolders`), so it swaps the old files for the new ones. A file encoding when RnHuntarr stops is queued again on the next start.
- **ENC-04** With `encoding_backup` on, each original is moved to the backup folder (`BACKUP_DIR`; `/backup` in Docker, a mount of its own) at its own path below it (`/music/A/B/01.flac` → `/backup/music/A/B/01.flac`). The folder is created before encoding, each new level with the original folder's mode (not the container's private umask), and checked writable, so an unwritable one fails the file early with the folder and RnHuntarr's uid/gid; an existing backup at that path is kept as it is (ENC-21). Backups are kept until restored or deleted by the user.
- **ENC-05** Restore puts the original back (from the backup to its old path) and then deletes the encoded file, and Lidarr rescans the folder: per file on the Encoder page (`POST /api/encoding/jobs/{id}/restore`), or every encoded file of an album with a backup from the album page's **Restore** (shown when there are any; asks first), `POST /api/instances/{id}/albums/{album_id}/restore`. `GET /api/instances/{id}/albums/{album_id}/encoding` gives the album's queued and restorable counts.
- **ENC-06** With `encoding_auto` on, every minute RnHuntarr asks each Lidarr instance for `history/since?eventType=trackFileImported` since its last look and queues those albums' files as ENC-02. The first look after it is turned on, or after a start, only notes the time: the existing library is never queued by itself.
- **ENC-07** The sidebar has **Encoder** (only while encoding is on) with the number of files queued or encoding. The Encoder page (`/encoder`) lists the queue (encoding first, then queued; file, album folder, target, status) and the latest finished files (result and reason, size before → after, time, Restore for an encoded file with a backup), refreshed every 3 s. **Pause** lets the current file finish and holds the rest (in memory: a restart resumes); **Resume**; **Cancel all** (asks first) cancels every queued file and stops the one encoding (its original untouched); **Clear** removes finished files from the list except encoded ones that can still be restored. `GET /api/encoding/queue?limit=` (counts, `active`, `recent`), `POST /api/encoding/pause|resume|cancel`, `DELETE /api/encoding/finished`. On a phone the tables stack (MOB-10).
- **ENC-08** On a Lidarr artist page each album's cover shows its track files' format in the bottom-right corner: Lidarr's quality name (FLAC, MP3-320, …) or **Mixed** when the files differ; nothing without files. `GET /api/instances/{id}/artists/{artistId}/albums` adds `qualities` from Lidarr's `trackfile?artistId=`.
- **ENC-09** (at the user's request) The Encoder page shows each file's ffmpeg command line (folded under its name, **ffmpeg command**): queued, encoding and finished files, not skipped ones. It is built from the file's format and quality as the encoder runs it, quoted for a POSIX shell. `GET /api/encoding/queue` adds `command` to each job.
- **ENC-10** (at the user's request) The file encoding now shows a progress bar and percentage on the Encoder page, from ffmpeg's `-progress` output (`out_time_us`) against the file's length (ffprobe `format=duration`); without a length it shows the spinner instead. While a file encodes the page refreshes every second. `GET /api/encoding/queue` adds `progress` (0–1, or null).
- **ENC-11** (at the user's request) On a Lidarr artist page each album has actions under its tile: a monitor toggle (LIB-08's bookmark icon; `PUT …/albums/{albumId}/monitored`) and, while encoding is on, **Encode** for an album whose files include a lossless Lidarr quality (FLAC, ALAC, WAV, APE, WavPack) other than the target format (FLAC counts as in the target when the target is FLAC). Lossy albums get no Encode, as their files would only be skipped (ENC-03). It queues the album like the album page's Encode (`POST …/albums/{albumId}/encode`) and says how many tracks were queued. `GET /api/encoding/queue` adds `format`, the target format.
- **ENC-12** (at the user's request) The Encoder page's Queue and Finished tables are paged, 10 files a page, each with its own first / previous / page n of m / next controls (shown once a list has more than one page); a page past the end, as the queue empties, moves back to the last page. `GET /api/encoding/queue?limit=&active_page=&recent_page=` pages each list by `limit`.
- **ENC-13** (at the user's request) The file encoding now shows an ETA beside its percentage ("45% · 12 min left"): the time since its progress was first reported, scaled by the progress still to go (so the probe or HandBrake's scan before the encode starts doesn't count). It shows once 3 s and 1 % have passed. `GET /api/encoding/queue` adds `eta_seconds` to each job (null otherwise).
- **ENC-13** (at the user's request) The Finished table links each file's folder back to the library page it came from (the Lidarr album, Sonarr season or Radarr movie); the Queue table's folder column does too. The file name links there too.
- **ENC-14** (at the user's request) While encoding is on, a green tick on a Lidarr artist's or album's cover says every one of its track files is in the encoding format (by file extension, e.g. `.mp3`); no tick when some aren't, nothing without files. Albums: `in_format` on `GET /api/instances/{id}/artists/{artistId}/albums`. Artists: `GET /api/instances/{id}/artists/formats` (`{artistId: bool}` for artists with files; one Lidarr `trackfile?artistId=` call per artist, six at a time), loaded after the gallery shows; once loaded, a *Not all MP3* box shows only the artists still to do.
- **ENC-15** (at the user's request) Settings → Encoding → **Parallel audio encoders** (`encoding_parallel`, 1–8, default 1) sets how many Lidarr files encode at once, each in its own audio lane; changes apply within 30 s. A lane claims its file with one conditional update, so no file is encoded twice. Video has its own setting (VENC-17). `encode_finished` (NOTIFY-05) is sent once all audio lanes have run dry, with their combined counts.
- **ENC-16** (at the user's request) The Encoder page has three tabs: **Queue** (the default: the files waiting and encoding), **History** (the finished files, with Clear) and **Reporting**. Its first report, **Music Compression**, shows the space saved by encoding music: the number of encoded Lidarr files and the sum of their sizes before and after, from the sizes logged as each was encoded (`GET /api/encoding/reports/music-compression`: `files`, `size_before`, `size_after`, `saved`). Restored files don't count; a file encoded twice counts both times, so the total is still the space saved. Clear hides encoded music files from History (`encode_jobs.cleared_at`) instead of deleting them, so the report keeps them; other finished files are deleted as before.
- **ENC-17** (at the user's request) On the album page, an encoded track whose original is in the backup folder gets a row directly below it for the original (its file name, format and size), with **Restore** (puts back that one file, as on the Encoder page, no confirm) and **Download** (`GET /api/encoding/jobs/{id}/backup`; the path comes from the job, never the request). The album's tracks carry it as `backup` (`job_id`, `name`, `size`), matched by the path the encoder wrote, newest encode first.
- **ENC-18** (at the user's request) An album of mixed formats encodes the rest: a file with a copy in the target format beside it (same name, the format's extension) is never queued, and one that gains such a copy while queued is skipped ("… already exists: not re-encoded"), not failed. The library's **Encode candidates** tab (LIB-37) lists every file Encode would queue (`GET /api/instances/{id}/encoding/candidates`: file, album folder, artist, quality, size), with Encode for one file (`POST /api/instances/{id}/trackfiles/{fileId}/encode`), for its album, and **Encode all** (`POST …/encoding/candidates/encode`).
- **ENC-19** (at the user's request) The Encoder page's Queue table shows each file's **Size**: for a file still waiting, read from disk each time the queue loads (`size_before` in `GET /api/encoding/queue`; empty if RnHuntarr can't find the file).
- **ENC-20** (at the user's request) The Encoder page's History tab lists each finished file's **Original** and **Encoded** size and the space **Saved** (with the percentage; "more" when the encoded file is bigger). It filters by file or folder name and by result, sorts by any column (newest finished first by default; sizes and dates biggest or newest first on the first click) and pages with a page size (10, 25, 50 or 100, kept in this browser). `GET /api/encoding/history?page=&size=&sort=&desc=&q=&status=` gives `total` and `items`; `sort` is `finished`, `file`, `status`, `before`, `after` or `saved`, `status` a finished result; anything else is a 400.
- **ENC-21** A file whose backup already exists (left by an earlier encode) is still encoded: the backup is kept, not overwritten, the library copy is replaced by the encode, and the job notes "Kept the existing backup."

### Video encoding — `VENC` (at the user's request)

- **VENC-01** Settings → Encoding → Video turns encoding on separately for Sonarr and Radarr (both off by default), each with its own HandBrake preset (default *Fast 1080p30*). The Encoder menu link shows while any of Lidarr, Sonarr or Radarr encoding is on.
- **VENC-02** Sonarr episode files and Radarr movie files are encoded with HandBrakeCLI (in the Docker image; `HANDBRAKE_PATH` elsewhere) using `--preset <name> -f av_mp4|av_mkv`. They share the Lidarr encode queue, one file at a time. The original is only read, never changed; HandBrake writes a hidden temp file in the output folder, renamed into place when it worked. Sonarr and Radarr are not told about the copy. An episode, a whole season (from the show page's season tiles or the season page) or a movie is queued with its Encode button; files already queued or already encoded are skipped. HandBrake runs at low priority (`nice -n 10` on Linux) with `--json` progress; a failure shows HandBrake's last error lines. A file isn't started without at least its own size free in the video folder, nor when a copy exists in any container.
- **VENC-03** The preset list is HandBrake's own (`HandBrakeCLI --preset-list`, read once), shown as "Category: Name" with the preset's description as help. Matroska and Production presets (and names with MKV or WebM) write `.mkv`, the rest `.mp4`. Queuing with a preset HandBrake doesn't have, or without HandBrakeCLI, is refused with the reason.
- **VENC-04** The output folder is `VIDEO_DIR` (`/video` in Docker), with `tv` (Sonarr) and `movies` (Radarr) folders made at start with the folder's own mode; temp files left by an encode that was cut off are removed then. Each copy mirrors the file's whole path below its app's folder: `/tv/Show/Season 1/Show - S01E01.mkv` → `/video/tv/tv/Show/Season 1/Show - S01E01.mp4`, so shows in different root folders or instances never share a copy; a path that would land outside is refused. Nothing is queued while the folder isn't there or isn't writable.
- **VENC-05** The library marks files with an encoded copy (found by that same path, as `.mp4` or `.mkv`): an Encoded badge on the episode row, the movie page and the movie's tile, or the queue state (queued, encoding, held). Episodes and movies with a file get a Download button for the original and, when encoded, one for the encoded copy (`GET /api/instances/{id}/videofiles/{fileId}/download[?encoded=true]`); paths come from the *arr, never the request. The media folders must be mounted at the paths Sonarr and Radarr use (read-only is enough).
- **VENC-06** An encoded copy can be deleted (`DELETE …/videofiles/{fileId}/encoded`) after a confirmation; only the copy goes. To encode a file again, delete its copy first.
- **VENC-07** Any waiting file can be held: it stays in the queue, skipped until resumed. Holding the file encoding now stops it (its temp file is removed) and holds it; resumed, it starts from the beginning. Cancel all cancels held files too.
- **VENC-08** Waiting files can be reordered by dragging their rows or with move-to-top / move-to-bottom buttons (`POST /api/encoding/jobs/{id}/move {index}`); the running file stays first. Files queued later still go last.
- **VENC-09** Settings → Encoding → Video: *Keep every audio track* (`--all-audio`) and *Keep subtitles* (`--all-subtitles --subtitle-burned=none`), both on by default, for Sonarr and Radarr alike; each job keeps the options it was queued with.
- **VENC-10** Two encode lanes run side by side: audio (Lidarr, ffmpeg) and video (Sonarr and Radarr, HandBrake), each one file at a time unless ENC-15 (audio) or VENC-17 (video) allows several side by side, so a long movie doesn't hold up albums. Pause, cancel all, hold and the queue order apply to both. The queue API gives each running file's `progress`.
- **VENC-11** *Keep only if smaller* (on by default): an encode no smaller than its original is discarded and the file marked Skipped with both sizes; it isn't queued again with the same preset.
- **VENC-12** *Encode new imports automatically*, per app (off by default): every minute, the files Sonarr or Radarr imported since the last look (`history/since`, `downloadFolderImported`) are queued; the first look only notes the time, so the existing library isn't queued.
- **VENC-13** Hardware encoding: the image's HandBrake can use NVIDIA NVENC (driver from the host, NVIDIA runtime) and Intel Quick Sync (runtime in the amd64 image, `/dev/dri` passed in; the entrypoint keeps the device groups, never group 0, when it drops to PUID/PGID). A hardware preset (NVENC, QSV, VCN, MF, VideoToolbox in its name) is offered only when `HandBrakeCLI --help` lists that encoder family, and queuing with one HandBrake can't use is refused.
- **VENC-14** *Leftover copies*: copies with no video file of the same name left in their original's folder are listed (`GET /api/encoding/leftovers`) and, after a confirmation, deleted with the folders that empties (`DELETE`). A copy is never counted while the top folder of its original is missing or empty (a mount that's down). Deleting one encoded copy also removes the folders it empties. Downloads serve only video files (by extension).
- **VENC-15** Upgrades: a copy older than its file (newest of the file's birth and modified times) belongs to an earlier file at that path: it doesn't count as encoded (the file can be queued again, the library shows it unencoded) and it is listed as a leftover. Once a new copy is made, the copies in its folder whose original is gone, and any other copy of that same file, are deleted.
- **VENC-16** Path translation, per app: *Sonarr's folder* (as Sonarr sees it, e.g. `/media/tv`) and *Same folder in RnHuntarr* (default `/tv`; `/movies` for Radarr). Every Sonarr/Radarr file path under that folder is read from RnHuntarr's folder instead, for queuing, auto-encode, downloads, deleting copies and the Encoded badge; copies mirror the translated path. A Windows *arr's path matches case-insensitively and its backslashes become slashes. Empty: no translation. The local folder must be a full path. A file RnHuntarr can't find names the setting.
- **VENC-17** (at the user's request) Settings → Encoding → **Parallel video encoders** (`video_parallel`, 1–4, default 1) sets how many Sonarr and Radarr files encode at once, each in its own video lane, claimed as in ENC-15. `encode_finished` is sent once all video lanes have run dry.

## 23. System load — `SYS` (at the user's request)

- **SYS-01** The sidebar footer has a small Rainmeter-style meter (*System load*): CPU, RAM (used / total), RnHuntarr's own CPU and memory, and the encoder's CPU while ffmpeg, ffprobe or HandBrakeCLI runs, each with a thin bar (accent; warning from 80 %, error from 95 %). It polls `GET /api/system/load` every 3 s (every second on the Performance page): `{cores, samples}`, up to 60 one-second samples (`cpu`, `memory_used`, `memory_total`, `app_cpu`, `app_memory`, `encoder_cpu`, `encoder_memory`, `encoder_processes`). CPU and memory are the whole machine's, read from `/proc/stat` and `/proc/meminfo` (in Docker that is the host); without `/proc` (not Linux) they are null and hidden. Percentages are of all cores. The server samples only while the endpoint was read in the last 15 s (OPS-04), and starts a fresh history after a pause.
- **SYS-02** Clicking the meter opens **Performance** (`/performance`), modelled on Windows Task Manager: a list of CPU, Memory, RnHuntarr and Encoder, each with a sparkline and its figures; the selected one gets a large chart of the last 60 seconds (newest on the right) and its details (utilization, cores; in use, available, total; memory, processes). On a phone the list sits above the chart.

## 24. Library cache — `CACHE` (at the user's request)

Sonarr, Radarr and Lidarr library reads answer from a SQLite table (`arr_cache`) and are kept current by invalidation.
Design, key list and the full invalidation matrix: `docs/CACHE.md`.

- **CACHE-01** The cached reads (shows, a show, its episodes; movies, a movie; artists, an artist, its albums, an album's tracks, an artist's tracks, artist formats; each instance's calendar ranges and Discover list) answer from the database when an entry exists, without waiting for the *arr. Discover's fresh window is 1 h.
- **CACHE-02** An entry older than the fresh window (60 s) is served and marked stale (`X-Cache: stale`); the UI then asks again with `?refresh=true`, which asks the *arr, stores the answer and returns it. Responses carry `X-Cache` (`live`, `fresh`, `stale`, `offline`), `X-Cache-Age` (seconds) and, when offline, `X-Cache-Error`.
- **CACHE-03** `?refresh=true` always asks the *arr; concurrent fetches of one entry share one call.
- **CACHE-04** Every RnHuntarr action that changes *arr data (monitored flags, deletes, Discover add and ignore, Upgrades/Missing ignore, audio encode and restore once Lidarr has rescanned) invalidates the entries it touched, even when the action fails part-way, so the follow-up read is live.
- **CACHE-05** Changes made in the *arr itself are picked up within about a minute from its history (imports, file deletes, renames, retags); after a restart the watcher catches up from the oldest cached entry (up to 24 h; older → all of the instance's entries are invalidated). Auto-encode (ENC-06, VENC-12) reads the same history.
- **CACHE-06** If the *arr can't be reached (timeout, connection error, 5xx) and an entry exists, it is served with a notice on the page ("Radarr is unreachable, so this is the data from 2 h ago"); a 4xx is not hidden.
- **CACHE-07** Encoded state, encode jobs, favourites, likes, `in_format`, local paths and links are computed per request; none is stored in the cache.
- **CACHE-08** Changing an instance's URL or API key, or deleting it, drops its entries; entries from an older cache shape are never read and are pruned.
- **CACHE-09** Settings → General → **Clear library cache** drops every entry; library pages have a reload button (`?refresh=true`).
- **CACHE-10** The daily prune deletes entries unread for 30 days (calendar ranges after 2 days).
- **CACHE-11** The cache holds only the trimmed records RnHuntarr already reads, never API keys.
- **CACHE-12** Invalidating an instance's show, movie or artist list drops global search's snapshot of it (LIB-26), so it rebuilds at the next search.

## 25. Health overview — `HEALTH` (at the user's request)

Each app's own list of problems, shown in RnHuntarr. Design and phase notes: `docs/HEALTH.md`.

- **HEALTH-01** A background `HealthMonitor` asks every enabled, configured Sonarr, Radarr, Lidarr, Prowlarr and SABnzbd instance (paused or not) for its health every 5 minutes, at most 4 at once, and at once when an instance is added or changed. Results are kept in memory. `HEALTH_BACKGROUND=false` turns the loop off (the test host sets it).
- **HEALTH-02** An issue is `{source, level, message, link}`; `level` is `error`, `warning` or `notice` (SABnzbd: `error` → error, else warning; both of its warning shapes are read); `ok` entries are dropped; `link` is kept only when it is http(s). Issues are ordered worst first, then by message.
- **HEALTH-03** `GET /api/health` returns `[{instance_id, app, name, url, online, checked_at, error, issues, hidden, hidden_issues}]`. `POST /api/health/check` asks every instance now, at most once per 30 s ("Check now" calls only), and returns the same body.
- **HEALTH-04** Home cards, the app pages' instance cards and the SABnzbd cards show a badge with the count of shown issues, coloured by the worst, with the worst message as its tooltip; none while offline. It opens a dialog: the issues with Help links, "Check now" and "Open {App}".
- **HEALTH-05** The sidebar shows a red or amber dot next to an app with any instance reporting errors or warnings.
- **HEALTH-06** Notices ("a new version is available") are left out unless Settings → General → **Show notices in health** is on (filtered on the server).
- **HEALTH-07** "Hide this issue" stores it in `health_hidden` (instance + SHA-256 of source and message); hidden issues don't count toward badges or dots and are listed under "Show N hidden issues", where "Show again" undoes it. When a hidden issue is no longer reported, its row is dropped, so it shows if it comes back; a changed message is a new issue. The daily prune drops rows of deleted instances.
- **HEALTH-08** A health check newer than the hunt loop's last look decides the card's Online/Offline; `/api/status` is unchanged.
- **HEALTH-09** Health calls use each app's normal client (SSL verification, timeout, no redirects) and never send or log API keys; an unreachable app is `online: false` with a sanitised error, logged once per outage.
- **HEALTH-10** Changes (an issue appears or clears, an app goes offline or comes back) raise an in-process `HealthChanged` event; nothing for the first result after start-up, and nothing appears or clears while an app is down.

## 26. Notifications — `NOTIFY` (at the user's request)

Messages about what the user would otherwise only see by opening RnHuntarr, sent to services they already use.
Supersedes D-8. Design, event audit and phase notes: `docs/NOTIFY.md`. "Downloaded" and "imported" messages are
not sent: the *arrs' own Connect settings already do that.

- **NOTIFY-01** Settings → **Notifications** holds up to 5 **targets**, each with a name, kind, URL, optional token, `enabled`, its events (NOTIFY-04) and optional quiet hours (NOTIFY-10). Each target card is its own form; the tab's "All targets" fieldset holds Public URL and Offline delay, saved with the page's Save.
- **NOTIFY-02** Kinds: **Discord** (webhook URL), **ntfy** (topic URL, optional access token), **Apprise** (posts `{title, body, type}` to the Apprise API URL given, e.g. `/notify/{key}`; with the token field set it is sent as `urls`) and **Webhook** (POSTs the NOTIFY-08 JSON, token sent as a bearer header). The kinds are one pure `NotifySenders.Request(target, message)` switch.
- **NOTIFY-03** URLs and tokens are secrets: write-only (answers carry `has_url`, `has_token`), never logged; log redaction also masks Discord webhook tokens. Absent or null keeps the stored value; `token: ""` clears it (the UI's "Remove token" checkbox). http/https only, no redirects, the general SSL setting and API timeout; errors shown are sanitised. Endpoints: `GET/POST /api/notifications/targets`, `PUT/DELETE /api/notifications/targets/{id}`, `POST /api/notifications/targets/{id}/test`, `GET /api/notifications/recent`.
- **NOTIFY-04** Events: `encode_failed`, `encode_finished`, `download_limit`, `app_offline` (with its `app_online` follow-up), `health_issue` (and its clearing), `sign_in_failed`, `hunt_command_failed`. New targets get all but `hunt_command_failed`. Sources call one `NotifyRules` method each (Encoder, DailyDownloadLimit, HuntContext, Auth); `NotifyRules` subscribes to `HealthChanged` (HEALTH-10).
- **NOTIFY-05** Grouping and debounce (constants except the offline delay): `encode_failed` within 2 minutes is one message (up to 5 names, then "and N more"); `encode_finished` is sent per encoder lane (audio, video) when it runs dry after encoding at least one file, with the counts and space saved; `app_offline` only after `notify_offline_minutes` (default 10, 5–120) unreachable, `app_online` only if `app_offline` was sent; a new health error or warning is confirmed 6 minutes later against `HealthMonitor.Current` (a newer check must still report it, not hidden; up to 3 waits) and its clearing is sent only if it was; `sign_in_failed` at the 5th failure from one address within 15 minutes (a wrong two-factor code counts), then at most once an hour per address.
- **NOTIFY-06** A message has a title, a plain-text body (no secrets, file names not paths), a level (`info`, `warning`, `error`) and a link to the RnHuntarr page when `public_url` is set. Discord: an embed coloured by level; ntfy: priority and tags by level; Apprise: `type` `info`/`warning`/`failure`.
- **NOTIFY-07** `Notifier.Raise` queues and never throws or blocks the source; `NotifyWorker` fans each message out on its own task. A failed send is retried after 30 s, 2 min and 10 min; then it is logged as a Warning and kept as the target's last error ("Last send failed …"); a success clears it. A failure to notify never notifies.
- **NOTIFY-08** Webhook body: `{event, level, title, body, link, instance: {id, app, name} | null, at}`, snake_case, UTC ISO 8601.
- **NOTIFY-09** **Send test** sends one attempt at once (no retries) and returns the result or the sanitised error.
- **NOTIFY-10** **Quiet hours** per target: a daily window in server local time (may cross midnight; start and end set together). Messages below `error` inside it are held; at its end one `quiet_summary` is sent (up to 10 titles with times, the highest held level), or the message itself if only one was held; nothing if the target was removed or turned off meanwhile.
- **NOTIFY-11** The last 50 sends (time, event, target, result; Send test as event `test`) are kept in memory and listed under the targets, refreshed every 15 s and after Send test. Held and grouped messages are in memory and lost on restart.

## 27. MariaDB storage — `DB` (at the user's request)

An optional MariaDB server in place of the SQLite file (ARCH-08). Design, decisions and part notes: `docs/DATABASE.md`.

- **DB-01** With `DB_ENGINE` unset, empty or `sqlite`, RnHuntarr behaves as before.
- **DB-02** `DB_ENGINE=mariadb` (alias `mysql`, any case) stores everything in the database named by `DB_CONNECTION_STRING`. Another engine, a missing connection string, or one without `Server=` or `Database=` stops startup saying what to set.
- **DB-03** Startup waits up to 60 s for the server, then stops naming host and port; wrong credentials stop it at once.
- **DB-04** MariaDB has its own migration set (`Data/Migrations/MariaDb`), applied at startup. A missing database is created as `utf8mb4` / `utf8mb4_bin` when the user may; otherwise the error gives the `CREATE DATABASE` and `GRANT` to run.
- **DB-05** Every table and text column uses `utf8mb4_bin`, so `=` and `ORDER BY` compare as on SQLite.
- **DB-06** Key and index string columns have fixed lengths on MariaDB (`MariaDbHuntarrDb.KeyLengths`).
- **DB-07** While the MariaDB database is empty and `rn-huntarr.db` exists, startup copies every row of every table, keeping ids, before serving requests or starting background services.
- **DB-08** The copy is one transaction with per-table row-count checks; any failure rolls back, names the table and stops startup; the next start tries again.
- **DB-09** Values too long for a MariaDB column refuse the copy before it starts, naming table, column and length.
- **DB-10** A database that already holds data is never copied into (an info line says the file is not used). The SQLite file is never deleted, renamed or written to by the copy; there is no copy back.
- **DB-11** The connection string's password never reaches a log line, error or API answer.
- **DB-12** `GET /api/system/info` gives `database` (`sqlite` or `mariadb`); the Settings info line shows it.
- **DB-13** The whole test suite runs on MariaDB (`RNH_MARIADB=1 RNH_TEST_DB=mariadb`; CI on 10.11 and 11.4), and a test fails when either context has model changes without a migration.
