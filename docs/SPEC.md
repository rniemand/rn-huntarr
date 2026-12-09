# rn-huntarr — Product Specification & Requirements

**Status:** Draft v1 · **Date:** 2026-12-09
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
queue-size limits. It also optionally removes stalled downloads (**Swaparr**).

It does **not** download anything itself, talk to indexers directly, or manage requests. It only calls the
*arr apps' own REST APIs.

## 2. Scope

### 2.1 In scope (parity with newtarr / Huntarr 6.6.3)

| Area | Summary |
|---|---|
| Supported apps | Sonarr (v3 API), Radarr (v3), Lidarr (v1), Readarr (v1), Whisparr v2 (v3 API), Whisparr v3 a.k.a. "Eros" (v3) |
| Multi-instance | Up to 9 instances per app, each with name/URL/API key/enabled |
| Hunt engine | One independent loop per app type; missing + upgrade hunts per instance per cycle |
| Search strategies | Sonarr: episodes / season packs / shows; Lidarr: artist / album; Eros: movie / scene; Radarr release-date type |
| Rate limiting | Items-per-cycle, sleep between cycles, hourly cap per app, max download-queue size, command wait/poll |
| De-duplication | "Stateful management": remember processed IDs per instance; reset after N hours or manually |
| Swaparr | Strike-based removal (+ blocklist) of stalled/slow/metadata-stuck downloads |
| Scheduler | Time/day-of-week actions: enable/disable apps, change hourly cap |
| History | Per-instance log of every item searched, searchable + paginated |
| Statistics | Lifetime "Searches Triggered"/"Upgrades Triggered" per app; live hourly API usage |
| Logs | Per-app log files, live streaming to the UI with filter/search |
| Manual controls | "Reset cycle" (run now), reset stats, reset state, reset Swaparr strikes, clear history, test connection |
| Auth | Single local user, optional TOTP 2FA, three auth modes (login / local-network bypass / no login for SSO proxy) |
| UI | Single-page web UI: Home dashboard, Apps (settings per app), Swaparr, History, Logs, Scheduling, Settings, User |
| Deployment | Single Docker container, port 9705, all state in `/config` |

### 2.2 Out of scope (explicitly dropped)

- Huntarr 7.x+ features: Requestarr, Prowlarr management, Plex OAuth, multi-user/roles, NZB/Torrent clients, built-in libraries.
- Telemetry, update checks, phone-home, sponsor/community promo panels, the "Cleanuperr" advert page.
- Windows service install/management (`--install-service` etc.) and PyInstaller bundling — **MAY** be added later.
- Container timezone switching (disabled upstream: `/api/settings/apply-timezone` returns "disabled").
- Stub endpoints `/api/hunt/start` and `/api/hunt/stop` (no-ops upstream).

---

## 3. Glossary

| Term | Meaning |
|---|---|
| **App / app type** | One of `sonarr`, `radarr`, `lidarr`, `readarr`, `whisparr` (Whisparr v2), `eros` (Whisparr v3). Plus pseudo-apps `swaparr`, `general`. |
| **Instance** | One configured server of an app type (name, URL, API key, enabled). |
| **Cycle** | One pass of an app loop over all its enabled instances, followed by a sleep. |
| **Missing** | Monitored item with no file (*arr "Wanted → Missing"). |
| **Upgrade / cutoff unmet** | Item that has a file below its quality profile's cutoff (*arr "Wanted → Cutoff Unmet"). |
| **Hunt** | Triggering an *arr search command for an item. |
| **Processed ID** | Media/entity ID already hunted for an instance; skipped until state resets. |
| **Hourly cap** | Max hunts per app per clock hour. |
| **Strike** | Swaparr counter for a queue item that looks stalled. |

---

## 4. Architecture (reference and target)

Reference implementation: one Python process = Waitress (8 threads) serving Flask + a background thread that
starts **one daemon thread per configured app type**, plus helper threads (hourly-cap reset, scheduler engine,
instance-list generator). All persistence is JSON files under `/config`. The UI is server-rendered Jinja shells
with vanilla JS that calls a JSON API.

```
 ┌───────────── container ───────────────────────────────────────────┐
 │  Web server (HTTP :9705) ── JSON API + static UI + SSE log stream │
 │        │ reads/writes                                             │
 │  /config/*.json  (settings, state, history, stats, schedule)      │
 │        │                                                          │
 │  Supervisor (every 15s: start/restart app loops for configured    │
 │  apps) ──► sonarr loop ─┐                                         │
 │              radarr loop ├─► *arr REST APIs (X-Api-Key)            │
 │              ...        ─┘                                        │
 │  Hourly-cap resetter (top of hour) · Scheduler (every 60s)        │
 └───────────────────────────────────────────────────────────────────┘
```

- **ARCH-01** MUST run the web server and hunt engine in one deployable unit (single container).
- **ARCH-02** MUST run each app type's hunt loop independently so a slow/broken app never blocks another.
- **ARCH-03** A supervisor MUST (re)start loops for app types that become configured (≥1 enabled instance with URL + key) and restart loops that crash, checking at least every 15 s.
- **ARCH-04** All configuration/state MUST live under one mounted directory (default `/config`, overridable by env var).
- **ARCH-05** Settings changes MUST take effect on the next cycle without restart (upstream: 5 s settings cache).
- **ARCH-06** Graceful shutdown on SIGTERM/SIGINT within Docker's 10 s window: signal loops to stop (checked between items and during sleeps/command polling), close the HTTP server, join threads with timeouts.
- **ARCH-07** Target stack is free to change (e.g. Go/Node/.NET + SQLite) **as long as behaviour and the config import path (OPS-03) are preserved**. Recommendation: SQLite instead of many JSON files to fix the race/atomicity issues in §15.

---

## 5. Configuration model

### 5.1 Per-app settings (sonarr, radarr, lidarr, readarr, whisparr, eros)

All share:

| Key | Type | Default | UI label / rule |
|---|---|---|---|
| `instances[]` | list | one empty "Default" | 1–9 instances |
| `instances[].name` | string | `"Default"` | Friendly name (used as instance key for state/history) |
| `instances[].api_url` | string | `""` | Base URL, e.g. `http://sonarr:8989`. Trimmed, trailing `/` and `\` stripped on save; `http://` prepended if scheme missing |
| `instances[].api_key` | string | `""` | *arr API key |
| `instances[].enabled` | bool | `true` | Toggle without deleting |
| `sleep_duration` | int s | `900` | "Time in seconds between processing cycles", min 60 |
| `hourly_cap` | int | `20` | "Maximum API requests per hour", 1–500 |
| `monitored_only` | bool | `true` | Only hunt monitored items |

App-specific:

| App | Key | Default | Values / meaning |
|---|---|---|---|
| Sonarr | `hunt_missing_items` | 1 | # missing *units* per cycle (unit depends on mode); 0 disables |
| Sonarr | `hunt_upgrade_items` | 0 | # upgrade units per cycle; 0 disables |
| Sonarr | `hunt_missing_mode` | `episodes` | `episodes` \| `seasons_packs` \| `shows` |
| Sonarr | `upgrade_mode` | `episodes` | `episodes` \| `seasons_packs` |
| Sonarr | `skip_future_episodes` | true | Skip episodes whose `airDateUtc` is in the future |
| Radarr | `hunt_missing_movies` / `hunt_upgrade_movies` | 1 / 0 | movies per cycle |
| Radarr | `skip_future_releases` | true | |
| Radarr | `release_type` | `physical` | `physical`→`physicalRelease`, `digital`→`digitalRelease`, `cinema`→`inCinemas` date used for "future" test |
| Lidarr | `hunt_missing_items` / `hunt_upgrade_items` | 1 / 0 | |
| Lidarr | `hunt_missing_mode` | `artist` | `artist` \| `album` |
| Lidarr | `skip_future_releases` | true | uses album `releaseDate` |
| Readarr | `hunt_missing_books` / `hunt_upgrade_books` | 1 / 0 | (missing counts **authors**, see HUNT-RD) |
| Readarr | `skip_future_releases` | true | uses book `releaseDate` |
| Whisparr v2 | `hunt_missing_items` / `hunt_upgrade_items` | 1 / 0 | legacy aliases `hunt_missing_scenes`/`hunt_upgrade_scenes` accepted |
| Whisparr v2 | `skip_future_releases` | true | uses `airDateUtc` |
| Eros (v3) | `hunt_missing_items` / `hunt_upgrade_items` | 1 / 0 | |
| Eros (v3) | `search_mode` | `movie` | `movie` \| `scene` |
| Eros (v3) | `skip_future_releases` | true | |

- **CFG-01** Loading settings MUST merge missing keys from built-in defaults (forward-compatible upgrades) and persist the merged result.
- **CFG-02** A corrupt settings file MUST be replaced by defaults (keep a `.bak` copy — upstream does not; improvement).
- **CFG-03** Legacy single-instance format (`api_url`/`api_key` at top level) MUST be read as one instance named "Default".
- **CFG-04** Max 9 instances per app; at least one instance row always shown (last one cannot be removed).
- **CFG-05** Renaming an instance SHOULD move its history and processed-ID state to the new name (upstream has `handle_instance_rename` for history only — state is lost). Prefer a stable instance UUID as the key and name as display only.

### 5.2 General settings (`general`)

| Key | Default | UI | Notes |
|---|---|---|---|
| `stateful_management_hours` | 168 | Stateful Management → "hours before state resets" (min 1) | Saving also updates the state lock expiry |
| `auth_mode` | derived | Security → Login / Local Bypass / No Login | Maps to the two flags below |
| `local_access_bypass` | false | | Skip login for private-range clients |
| `proxy_auth_bypass` | **true** (newtarr default) | | Disable auth entirely (SSO proxy in front) |
| `ssl_verify` | true | "Verify SSL certificates" | Applies to all *arr calls |
| `api_timeout` | 120 s | Advanced, min 10 | Per *arr request |
| `command_wait_delay` | 1 s | Advanced, min 1 | Poll interval for *arr command status |
| `command_wait_attempts` | 600 | Advanced, min 1 | Max polls before giving up |
| `minimum_download_queue_size` | -1 | Advanced "max queue size", min -1 | **Misnamed: it is a MAXIMUM.** -1 = disabled. Skip instance if queue ≥ value |
| `log_refresh_interval_seconds` | 30 | Advanced, min 5 | UI log refresh |
| `debug_mode` | false | System → "Enable verbose logging" | Switches log level to DEBUG live |
| `display_community_resources` | true | | Out of scope (drop) |
| `check_for_updates`, `enable_notifications`, `notification_level`, `ui_theme` | — | | Present but non-functional upstream → drop or implement deliberately |

- **CFG-10** Saving general settings MUST apply log-level changes immediately.

### 5.3 Swaparr settings (`swaparr`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | false | Master switch |
| `max_strikes` | 3 | 1–10 strikes before removal |
| `max_download_time` | `"2h"` | `<int><m|h|d>`; ETA ≥ this earns a strike. Invalid → 2h |
| `ignore_above_size` | `"25GB"` | `<number><B|KB|MB|GB|TB>` (binary multiples); items ≥ this are never touched. Invalid → 25GB |
| `remove_from_client` | true | Pass `removeFromClient=true` to *arr |
| `dry_run` | false | Log decisions, never delete |

---

## 6. Hunt engine

### 6.1 App loop (per app type) — `HUNT-LOOP`

Each cycle, in order:

1. **HUNT-01** Reload that app's settings (and general settings). On failure wait 60 s and retry.
2. **HUNT-02** Run the state-expiry check (§7). *(Must actually work — see DEF-01.)*
3. **HUNT-03** Resolve instances: enabled, URL and key non-empty. None → log warning, sleep `sleep_duration`, next cycle.
4. For each instance (stop immediately if shutdown requested):
   1. **HUNT-04** Connection check: `GET {url}/api/{v}/system/status` with `X-Api-Key`. Fail → log, skip instance.
   2. **HUNT-05** Hourly-cap check (§8.1). Exceeded → log "`<APP>` hourly cap reached N of M", skip instance.
   3. **HUNT-06** Queue check: if `minimum_download_queue_size ≥ 0` and the instance's queue `totalRecords ≥` it → skip instance. Queue-read errors → proceed anyway.
   4. **HUNT-07** If missing-count > 0: run the app's *missing* strategy (§6.3).
   5. **HUNT-08** If upgrade-count > 0: run the app's *upgrade* strategy (§6.3).
   6. **HUNT-09** If Swaparr enabled: run Swaparr against this instance (§9).
   7. 1 s pause before the next instance.
   Errors inside one step MUST be logged and MUST NOT abort the other steps/instances.
5. **HUNT-10** Log cycle summary and "Next `<APP>` cycle will begin at `<datetime>`"; expose that time to the UI (SHOULD — upstream only logs it).
6. **HUNT-11** Sleep `sleep_duration`, waking every ≤1 s to check for (a) shutdown, (b) a **manual cycle reset** request for this app → start the next cycle immediately.

### 6.2 Common hunt rules

- **HUNT-20** Selection MUST be random among eligible, not-yet-processed candidates (spreads load and avoids always hitting the same items).
- **HUNT-21** `monitored_only` MUST filter on the item **and** its parent where the *arr exposes it (series/artist/author monitored).
- **HUNT-22** Future-release filter: drop items whose relevant date is in the future (per app field in §5.1). Items with **no** date: Sonarr/Radarr drop them; Lidarr/Readarr/Whisparr keep them (keep upstream behaviour unless decided otherwise — see Q-3).
- **HUNT-23** After a search command is accepted, MUST: mark the ID(s) processed for the instance, append a history entry (§10), increment the stat counter (§11) and the hourly-cap counter.
- **HUNT-24** Where the strategy waits for completion: poll `GET /api/{v}/command/{id}` every `command_wait_delay` s up to `command_wait_attempts`; `completed` = success, `failed`/`aborted` = failure, timeout = failure (logged). `delay ≤ 0` or `attempts ≤ 0` = don't wait.
- **HUNT-25** Every *arr request MUST send `X-Api-Key`, honour `api_timeout` and `ssl_verify`, and send a `User-Agent` identifying this app.
- **HUNT-26** List calls that page MUST retry each page up to 2 extra times with a 3 s back-off (6 s on timeout).
- **HUNT-27** Stop requests MUST be honoured between items and during command polling.

### 6.3 Per-app strategies

#### Sonarr (`/api/v3`)

**Missing — `episodes` mode (HUNT-SN-1)**
1. `GET wanted/missing?page=1&pageSize=1&includeSeries=true` → `totalRecords`.
2. Pick a random page (page size 100), fetch it, filter monitored (episode **and** series), random-sample `hunt_missing_items`.
3. Apply future filter (`airDateUtc`), then drop processed episode IDs. *(Note: sampling before filtering can yield fewer than requested; replacement SHOULD filter first then sample.)*
4. Group by series; per series `POST command {name:"EpisodeSearch", episodeIds:[…]}`; wait for completion.
5. On success: mark each episode ID processed, history "`<Series> - SxxEyy - <Title>`", stats `hunted` +1 per episode.

**Missing — `seasons_packs` mode (HUNT-SN-2)** (recommended for torrent users)
1. Fetch **all** `wanted/missing` (pageSize 1000, all pages), filter monitored.
2. Group into (series, season) with missing-episode counts; drop processed keys `"{seriesId}_{season}"`; shuffle.
3. For up to `hunt_missing_items` seasons: `POST command {name:"SeasonSearch", seriesId, seasonNumber}`; mark processed; history "`<Series> - Season N (contains K missing episodes)`"; stats `hunted` +K; optionally wait.
4. **Gap:** this mode ignores `skip_future_episodes` upstream — replacement MUST apply it (exclude seasons whose missing episodes are all unaired).

**Missing — `shows` mode (HUNT-SN-3)**
1. `GET series`, filter monitored, shuffle, inspect up to 50 series: `GET episode?seriesId=X`, missing = `hasFile == false` (+monitored).
2. Drop processed series IDs; random-sample `hunt_missing_items` series.
3. Per series: future-filter its missing episodes, `EpisodeSearch` all of them; mark each episode and the series processed; history per episode + "`<Series> - Complete Series (N episodes)`"; stats `hunted` +N.

**Upgrade — `episodes` mode (HUNT-SN-4)**
Random page of `wanted/cutoff` (as HUNT-SN-1), sample `hunt_upgrade_items`, **always** drop unaired, drop processed, group by series → `EpisodeSearch`, wait; on success mark processed, stats `upgraded` +1/episode, history per episode (`GET episode/{id}` for names).

**Upgrade — `seasons_packs` mode (HUNT-SN-5)**
Random page sample of `10 × hunt_upgrade_items` cutoff-unmet episodes, drop unaired, group by (series, season), shuffle, take `hunt_upgrade_items` → `SeasonSearch`, wait; mark every episode processed, `upgraded` +1/episode, single history entry "`<Series> - Sxx - COMPLETE SEASON PACK`". **Gap:** does not skip processed seasons upstream — replacement MUST.

*(A `shows` upgrade mode exists in code but is not reachable from the UI; MAY expose it.)*

#### Radarr (`/api/v3`)

- **HUNT-RA-1 Missing:** `GET movie`; missing = `hasFile == false` (+ `monitored` if monitored_only); future filter on the `release_type` date field (movies without that date are dropped); drop processed; random-sample `hunt_missing_movies`; one `POST command {name:"MoviesSearch", movieIds:[id]}` per movie (no wait). History "`<Title> (<Year>)`", `hunted` +1.
- **HUNT-RA-2 Upgrade:** `GET movie` + `GET qualityprofile`; build per-profile rank of qualities from profile `items` (groups share one rank); a movie is cutoff-unmet if it has a file and `rank(file quality) < rank(profile.cutoff)`. **The cutoff can be a quality *group* id** — the rank map MUST include group ids (upstream bug, DEF-07). Alternatively use `wanted/cutoff` (Radarr v4+). Random-sample, `MoviesSearch` each, `upgraded` +1.

#### Lidarr (`/api/v1`)

- **HUNT-LI-1 Missing, `artist` mode:** fetch all `wanted/missing` albums (paged), filter album+artist monitored, future filter on `releaseDate`; group by `artistId`; drop processed artists; sample `hunt_missing_items` artists; per artist `POST command {name:"ArtistSearch", artistId}`; mark artist + each of its missing albums processed; history "`<Artist>`"; `hunted` +1 per artist. 0.1 s gap between triggers.
- **HUNT-LI-2 Missing, `album` mode:** drop processed album IDs; sample `hunt_missing_items`; **one** `AlbumSearch {albumIds:[…]}` for the batch; history "`<Artist> - <Album>`" per album. Stats SHOULD be +1 per album (upstream increments once per batch — DEF-04).
- **HUNT-LI-3 Upgrade:** all `wanted/cutoff` albums (paged), monitored filter, drop processed, sample `hunt_upgrade_items`, one `AlbumSearch`; `upgraded`; history per album.

#### Readarr (`/api/v1`)

- **HUNT-RD-1 Missing:** fetch `wanted/missing` (paged); group by `authorId`; drop processed authors; sample `hunt_missing_books` **authors**; per author `POST command {name:"BookSearch", bookIds:[all that author's missing books]}`; mark author processed; history "`<Author> - <Book>`" per book; `hunted`. Future filter on `releaseDate`. UI label MUST say "authors per cycle" (upstream says "books" — misleading).
- **HUNT-RD-2 Upgrade:** `wanted/cutoff`, future filter (books without date kept), drop processed, sample `hunt_upgrade_books`, `BookSearch`, `upgraded`, history "`<Author> - <Book>`".

#### Whisparr v2 (`whisparr`, `/api/v3`, Sonarr-like)

- **HUNT-WH-1 Missing:** `GET wanted/missing?pageSize=1000&sortKey=airDateUtc&sortDirection=descending`, monitored filter, future filter on `airDateUtc` (undated kept), drop processed, sample, `EpisodeSearch {episodeIds:[id]}` **per item**; history "`<Title> - SxxEyy`"; `hunted` +1. Stop once the per-cycle count is reached.
- **HUNT-WH-2 Upgrade:** same against `wanted/cutoff`; `upgraded`.
- Only the first 1000 records are considered upstream — replacement SHOULD page or use random-page sampling.

#### Whisparr v3 / Eros (`eros`, `/api/v3`, Radarr-like)

- **HUNT-ER-1 Missing:** `search_mode=movie` → `GET movie`, missing = `hasFile == false`; `search_mode=scene` → `GET scene/missing?pageSize=1000`, falling back to movie mode on error. Monitored + future (`airDateUtc`) filters, drop processed, sample, search **one item per command**.
- **HUNT-ER-2 Upgrade:** movie mode → `GET movie` where `hasFile && qualityCutoffNotMet`; scene mode → `scene/cutoff?pageSize=1000` (fallback movie).
- **HUNT-ER-3 Search command:** the v3 API was unstable; upstream tries in order `MoviesSearch`, `MovieSearch`, each with int then string IDs, with and without `updateScheduledTask/runRefreshAfterSearch/sendUpdatesToClient:false`, and takes the first response containing an `id`. Replacement SHOULD detect the working command once per instance (cache) instead of trying 8 variants per item.

---

## 7. Stateful management (de-duplication) — `STATE`

- **STATE-01** Per (app, instance) keep a set of processed IDs (strings). Key formats in use: episode/movie/album/book/item id; season `"{seriesId}_{season}"`; series id; artist id; author id; legacy `"{seriesId}_{episodeId}"`.
- **STATE-02** A candidate whose ID is in the set MUST be skipped.
- **STATE-03** A global "lock" records `created_at` and `expires_at = created_at + stateful_management_hours`. When now ≥ `expires_at`, **all** processed-ID sets MUST be cleared and a new lock created (makes everything eligible again).
- **STATE-04** Changing `stateful_management_hours` MUST recompute `expires_at` from the existing `created_at`.
- **STATE-05** UI MUST show lock created/expiry times and offer **Reset state now** (confirmation required).
- **STATE-06** API: `GET /api/stateful/info` → `{created_at_ts, expires_at_ts, interval_hours}`; `POST /api/stateful/reset`; `POST /api/stateful/update-expiration {hours:int>0}`.
- **STATE-07** SHOULD allow resetting per app / per instance (upstream: global only, plus some dead per-app endpoints).
- **STATE-08** Processed sets SHOULD be bounded (upstream legacy code truncated to the last 1000) or stored in a DB table with timestamps so expiry can be per-ID (improvement: re-eligible N hours after *that item* was searched rather than a global wipe).

---

## 8. Rate limiting

### 8.1 Hourly cap — `CAP`

- **CAP-01** Per app type keep `api_hits` for the current clock hour. Reset all to 0 at minute :00 (checked every 30 s, plus on startup if at :00). *Recommendation:* store the hour bucket with the counter so a missed reset can't carry over.
- **CAP-02** Incremented together with the `hunted`/`upgraded` stat (i.e. it counts **items hunted**, not raw HTTP calls — season-pack mode adds one per missing episode in the season). Decide and document semantics (Q-1).
- **CAP-03** Checked once per instance before hunting; MUST also stop mid-batch when the cap is hit (upstream can overshoot — DEF-05).
- **CAP-04** Log warnings at 80 % and 100 % of the cap.
- **CAP-05** `GET /api/hourly-caps` → `{caps:{app:{api_hits}}, limits:{app:hourly_cap}}`; dashboard shows "N / limit" per app, refreshed every 30 s, with colour states (normal / ≥80 % / exceeded).

### 8.2 Queue limit — see HUNT-06. Queue size = `totalRecords` of `GET queue?page=1&pageSize=1` (Sonarr/Radarr/Whisparr) or list length (Lidarr/Readarr v1).

### 8.3 Manual cycle reset — `RESET`

- **RESET-01** `POST /api/cycle/reset/{app}` (app must be configured) signals that app's loop to end its sleep and start a new cycle within ~1 s. Upstream uses a marker file `/config/reset/{app}.reset`; an in-process signal is fine.
- **RESET-02** Dashboard shows a reset/"run now" button per app card.

---

## 9. Swaparr (stalled-download remover) — `SWAP`

Runs after each instance's hunts (same cadence as that app's `sleep_duration`) when enabled. Applies to all six apps.

- **SWAP-01** Fetch the full queue: `GET /api/{v}/queue?page=N&pageSize=100` until all records read (v3 apps: `records`/`totalRecords`; v1 apps: list).
- **SWAP-02** Normalise each record to `{id, name (movie/series/album/book title or record title), size, status (lowercased), eta seconds (parsed from timeleft "HH:MM:SS"), error_message}`.
- **SWAP-03** Persist per app (SHOULD be per instance — upstream mixes instances, DEF-08): `strikes` `{queueId: {strikes, name, first_strike_time, last_strike_time, removed?, removed_time?}}` and `removed_items` `{hash(name+size): {name, size, removed_time, reason}}`.
- **SWAP-04** Drop strike entries whose queue id no longer exists; drop removed-item records older than 30 days.
- **SWAP-05** Decision per item, in order:
  1. Hash matches an item removed < 7 days ago → **re-remove** immediately (it reappeared).
  2. `size ≥ ignore_above_size` → ignore.
  3. `status == "delay"` → ignore.
  4. `status == "queued"` and no metadata problem → start a 1-hour grace timer on first sight; ignore while within it.
  5. Strike if: metadata problem (`"metadata"` in status or error message) → reason "Metadata"; else `eta ≥ max_download_time` → "ETA too long"; else `eta == 0` and status not queued/delay → "No progress".
  6. When strikes ≥ `max_strikes` → `DELETE /api/{v}/queue/{id}?removeFromClient={bool}&blocklist=true`; record in removed_items.
- **SWAP-06** `dry_run` MUST log "Would Remove"/"Would Re-remove" and never delete.
- **SWAP-07** API: `GET /api/swaparr/status` → `{enabled, settings, statistics:{app:{total_tracked, currently_striked, removed}}}`; `GET|POST /api/swaparr/settings`; `POST /api/swaparr/reset {app_name?}` clears strikes (one app or all).
- **SWAP-08** UI: Swaparr page with settings form, "Beta – only for torrent users" note, and a status table per app. Item names MUST be rendered as text (XSS, §14.1).
- **SWAP-09** Swaparr removals SHOULD be written to History under app `swaparr` (the history store supports it; upstream never writes) and to the Swaparr stat.

---

## 10. History — `HIST`

- **HIST-01** Each hunt appends `{date_time (unix), date_time_readable, processed_info (display name), id, instance_name, operation_type: missing|upgrade, app_type}`, newest first, per (app, instance).
- **HIST-02** `GET /api/history/{app|all}?search=&page=&page_size=` → `{entries[] (+how_long_ago "N minutes ago"), total_entries, total_pages, current_page}`; page sizes 10/20/30/50/100/250/1000 (default 20); search is case-insensitive over name, instance name and id; page clamped to range.
- **HIST-03** `DELETE /api/history/{app|all}` clears history (UI confirmation required).
- **HIST-04** UI History page: app filter (All, each app, Swaparr), search box, page-size select, table *Processed Information · Operation · ID · Instance · How long ago*, prev/next pagination, Clear button, empty and loading states.
- **HIST-05** SHOULD add retention (max entries or days) — upstream grows unbounded.

## 11. Statistics & dashboard — `STAT`

- **STAT-01** Lifetime counters per app: `hunted` ("Searches Triggered") and `upgraded` ("Upgrades Triggered"); persisted atomically (write temp + rename).
- **STAT-02** `GET /api/stats` → `{success, stats:{app:{hunted, upgraded}}}`; `POST /api/stats/reset {app_type?}` resets one app or all (confirmation in UI).
- **STAT-03** Home dashboard ("Live Hunts Executed"): one card per app (only configured apps highlighted) showing connection status (`GET /api/status/{app}` → `{total_configured, connected_count}`, checked with ≤5 s timeout), hunted/upgraded counters, hourly-cap meter, and a cycle-reset button.
- **STAT-04** SHOULD also show per-app "next cycle at" / currently running state (upstream only logs it).

## 12. Scheduler — `SCHED`

- **SCHED-01** Schedule entries: `{id, time:{hour, minute} (or hour/minute), days:[monday…sunday] (empty = every day), action, app, enabled}` stored grouped by app (`global`, `sonarr`, …).
- **SCHED-02** Actions: `enable`/`resume`, `disable`/`pause`, `api-N` / "API Limits N" (UI offers 5, 10, 20, 30, 50, 100) which sets `hourly_cap`.
- **SCHED-03** Targets: `global` (all six apps), one app (all its instances), or **one instance** (UI offers "Sonarr Instance 1" etc. — upstream engine does not resolve instance targets, DEF-03; replacement MUST).
- **SCHED-04** Engine checks every 60 s; an entry fires if enabled, today matches, and now is within [time, time+4 min). Each entry fires at most once per day.
- **SCHED-05** Enable/disable MUST NOT destroy the user's own per-instance `enabled` choices (upstream flips every instance's `enabled` flag, so "enable" re-enables instances the user had deliberately disabled — DEF-02). Use a separate `paused` flag/state.
- **SCHED-06** Keep an in-memory (SHOULD be persisted) execution log of the last 50 runs `{timestamp, id, action, app, status: success|error|skipped|info, message}`; `GET /api/scheduler/history`.
- **SCHED-07** API: `GET /api/scheduler/load`, `POST /api/scheduler/save` (validate shape), corrupted file → back up and reset.
- **SCHED-08** UI Scheduling page: hour/minute pickers, day checkboxes, action select, app/instance select (populated from configured instances, display names "Whisparr V2"/"Whisparr V3"), Add button, list of schedules with delete, empty state, execution history.

## 13. Logs — `LOG`

- **LOG-01** Separate log files per app (`sonarr.log` … `swaparr.log`) plus system log (`huntarr.log`); format `YYYY-MM-DD HH:MM:SS - <logger> - LEVEL - message`; also to stdout. Level INFO, DEBUG when `debug_mode`.
- **LOG-02** SHOULD rotate (size/age) — upstream never rotates.
- **LOG-03** `GET /logs?app=all|system|<app>` Server-Sent Events: on connect send the last ~5 KB, then tail new lines (≤100 lines per read), prefix `[APP]` in `all` mode, keep-alive comment every ~15 s, max 10 concurrent streams (429 beyond), `Cache-Control: no-cache`, `X-Accel-Buffering: no`.
- **LOG-04** UI Logs page: app selector (All, each app, Swaparr, System), connection status indicator, auto-scroll toggle, client-side search with result count and clear, clear view button, level colouring. Lines MUST be rendered as text.
- **LOG-05** API keys MUST be redacted from all logs.

## 14. Authentication & user — `AUTH`

- **AUTH-01** Three modes (General → Security):
  - **Login** — session required for everything except static assets, login, setup, health.
  - **Local bypass** — no login for clients in 127.0.0.1, ::1, 10/8, 172.16/12, 192.168/16; others must log in.
  - **No login** — auth disabled; intended behind an SSO reverse proxy (newtarr default).
- **AUTH-02** First run with no user and auth enabled → redirect to **Setup** wizard: choose auth mode → create account (username ≥3 chars, password ≥8 chars, confirm) → optional 2FA → done.
- **AUTH-03** Login: username + password (+ 6-digit TOTP if enabled); response distinguishes "2FA required"; session cookie `HttpOnly`, `SameSite=Lax`, sliding 7-day expiry; logout clears it. Unauthenticated page requests → redirect to `/login`; API → 401 JSON.
- **AUTH-04** User page: change username (requires password), change password (requires current), enable 2FA (QR code + secret with copy button, verify code to activate), disable 2FA (requires password **and** current code).
- **AUTH-05** In bypass modes the UI hides the user menu (`GET /api/get_local_access_bypass_status` → `{isEnabled}`).

### 14.1 Security requirements (from upstream audit — must be fixed, not ported)

Upstream ships 5 critical / 14 high findings (`SECURITY-AUDIT.md`). The replacement MUST:

- **SEC-01** Generate a random secret key on first run and persist it (upstream hardcodes `dev_key_for_sessions`).
- **SEC-02** Hash passwords with bcrypt/argon2 (upstream: salted single SHA-256). Store the username in clear (upstream hashes it, which breaks display).
- **SEC-03** Persist sessions (or use signed tokens) so restarts don't log everyone out; bound absolute lifetime.
- **SEC-04** Only trust `X-Forwarded-For` from configured trusted proxies; otherwise use the socket address for local-bypass decisions.
- **SEC-05** CSRF protection on all state-changing endpoints; no wildcard CORS.
- **SEC-06** Never render server/user data with `innerHTML` (logs, Swaparr names, settings values, errors, schedules); add a strict CSP and standard security headers.
- **SEC-07** Never return API keys to the browser in clear after save (mask; send only on explicit reveal or not at all).
- **SEC-08** Rate-limit login; generic error messages (no username enumeration).
- **SEC-09** Test-connection endpoints accept only http/https, return sanitised errors (limit SSRF blast radius).
- **SEC-10** Container runs as non-root (PUID/PGID), config files `0600`.
- **SEC-11** Validate every API input (types, ranges from §5) server-side.

## 15. Known upstream defects (do NOT replicate)

| ID | Defect | Required behaviour |
|---|---|---|
| DEF-01 | The stateful lock expiry (`check_expiration`) is **never called**, so processed IDs are never auto-reset; the loop's `check_state_reset` only clears an unused legacy store (`/config/state/...`). | STATE-03 must actually run each cycle. Single state store. |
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
| DEF-14 | `minimum_download_queue_size` is actually a maximum. | Rename to `max_download_queue_size`, migrate old key. |

## 16. HTTP API (parity surface)

All JSON unless noted. Auth per §14.

| Method & path | Purpose |
|---|---|
| `GET /ping` | Health → `{"status":"OK"}` (no auth) |
| `GET /version.txt` | Plain-text version |
| `GET /api/settings` | All settings by app |
| `GET/POST /api/settings/{app}` | Read / save one app's settings (URL normalisation on save) |
| `POST /api/settings/general` | Save general (+ `auth_mode` mapping, lock expiry update, log level) |
| `POST /api/settings/reset {app}` | Restore defaults for an app |
| `GET /api/configured-apps` | `{app: bool}` |
| `GET /api/status/{app}` | `{total_configured, connected_count}` |
| `POST /api/{app}/test-connection {api_url, api_key, api_timeout?}` | Probe `system/status`; returns `{success, message, version}` with friendly errors (DNS, refused, 401 bad key, 403, 404 not an *arr, 5xx, timeout) |
| `GET /api/stats`, `POST /api/stats/reset` | §11 |
| `GET /api/hourly-caps` | §8.1 |
| `POST /api/cycle/reset/{app}` | §8.3 |
| `GET /api/stateful/info`, `POST /api/stateful/reset`, `POST /api/stateful/update-expiration` | §7 |
| `GET/DELETE /api/history/{app}` | §10 |
| `GET /api/scheduler/load`, `POST /api/scheduler/save`, `GET /api/scheduler/history` | §12 |
| `GET /api/swaparr/status`, `GET/POST /api/swaparr/settings`, `POST /api/swaparr/reset` | §9 |
| `GET /logs?app=` | SSE log stream |
| `GET/POST /login`, `POST /logout`, `GET/POST /setup` | §14 |
| `GET /api/user/info`, `POST /api/user/change-username`, `POST /api/user/change-password`, `POST /api/user/2fa/setup`, `POST /api/user/2fa/verify`, `POST /api/user/2fa/disable`, `GET /api/get_local_access_bypass_status` | §14 |

The API is internal (UI-only) upstream; we are not bound to its exact shape except where noted, but a stable,
documented API (OpenAPI) is **SHOULD** so it can be scripted.

## 17. Web UI — `UI`

- **UI-01** Single-page app with left sidebar: **Home**, **Apps** (sub-nav: Sonarr, Radarr, Lidarr, Readarr, Whisparr V2, Whisparr V3), **Swaparr**, **History**, **Logs**, **Scheduling**, **Settings**, **User** (hidden in bypass modes), version in footer.
- **UI-02** App settings page per app: instance cards (name, URL, API key masked, enabled toggle, **Test Connection** button with inline result + version, remove), **Add Instance** (max 9), Search Settings and Additional Options per §5.1, every field with a help tooltip.
- **UI-03** Save/Reset buttons enabled only when the form is dirty; warn on navigating away with unsaved changes.
- **UI-04** Settings page: System (debug), Stateful Management (hours + lock info + reset), Security (auth mode, SSL verify), Advanced (§5.2).
- **UI-05** Dark theme default; responsive/mobile layout.
- **UI-06** All destructive actions (reset stats/state/strikes, clear history, delete schedule, remove instance) require confirmation.

## 18. Deployment & non-functional — `OPS`

- **OPS-01** Docker image, port **9705** (env `PORT`), volume `/config`, env `TZ`; healthcheck on `/ping`; restart-safe.
- **OPS-02** On-disk layout (reference — for import, OPS-03):
  ```
  /config/{sonarr,radarr,lidarr,readarr,whisparr,eros,general,swaparr}.json   settings
  /config/stateful/lock.json, /config/stateful/<app>/<instance>.json           processed IDs
  /config/tally/media_stats.json, /config/tally/hourly_cap.json                stats, caps
  /config/history/<app>/<instance>.json                                        history
  /config/scheduler/schedule.json                                              schedules
  /config/swaparr/<app>/{strikes,removed_items}.json                            swaparr state
  /config/user/credentials.json                                                user (SHA-256 — force reset on import)
  /config/logs/*.log                                                           logs
  ```
- **OPS-03** **Import:** on first start, if newtarr/Huntarr 6.x files are present, import settings, schedules, history, stats and processed IDs. Credentials cannot be migrated (hash scheme) → require re-setup.
- **OPS-04** Resource use: idle CPU ≈ 0; memory SHOULD stay < 150 MB with 6 apps × 9 instances.
- **OPS-05** Reasonable load on *arr: never fetch full libraries more often than once per cycle per instance; prefer `wanted/*` endpoints with random-page sampling.
- **OPS-06** Unit tests for every selection strategy and Swaparr decision table using recorded *arr API fixtures; integration test against real Sonarr/Radarr containers in CI.

## 19. Open questions

- **Q-1** Hourly cap: count search *commands* sent, items searched, or raw HTTP calls? (Upstream: items.) Recommendation: count search commands, display both.
- **Q-2** Keep global state wipe, or per-item re-eligibility after N hours (STATE-08)? Recommendation: per-item.
- **Q-3** Undated items: hunt or skip? Upstream differs by app.
- **Q-4** Notifications (Discord/Apprise) — upstream had settings but no implementation. In or out for v1?
- **Q-5** Do we still need Whisparr v2/v3 and Readarr (Readarr is retired upstream)? Keep for parity, low priority?
- **Q-6** Tech stack choice (ARCH-07).

## 20. Suggested delivery phases

1. **Core:** config store + import, Sonarr & Radarr hunts (all modes), state, hourly cap, queue limit, cycle reset, logs, minimal UI (apps + home + logs), no-login mode, Docker.
2. **Breadth:** Lidarr, Readarr, Whisparr v2, Eros; History; Stats dashboard; Settings page.
3. **Ops:** Swaparr, Scheduler, auth modes + 2FA, security hardening (§14.1).
4. **Polish:** OpenAPI, notifications (if Q-4), per-item state expiry, metrics.
