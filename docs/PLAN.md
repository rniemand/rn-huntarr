# rn-huntarr — Implementation plan

Breaks [SPEC.md](SPEC.md) into small slices. Each slice is one branch and one PR. It should be reviewable in one sitting,
leave `main` green, and add something that can be demoed or tested. Requirement IDs refer to the spec. If the spec
and this plan disagree, the spec wins; fix the plan.

**Status legend:** `todo` · `doing` · `done` · `skip`

## Progress

| # | Slice | Milestone | Status |
|---|---|---|---|
| S01 | Solution scaffold, health, CI | M0 Foundation | done |
| S02 | SQLite schema, migrations, settings model + validation | M0 Foundation | done |
| S03 | Logging (per-app files, rotation, redaction) | M0 Foundation | done |
| S04 | Settings & instance API | M0 Foundation | done |
| S05 | *arr HTTP client + test connection | M0 Foundation | done |
| S06 | Supervisor + instance loop skeleton, run-now, pause | M1 Engine | done |
| S07 | Hunt bookkeeping: state, cap, queue gate, history/stats writes, candidate selector | M1 Engine | done |
| S08 | Radarr strategies | M1 Engine | done |
| S09 | Sonarr `episodes` (missing + upgrade) | M1 Engine | done |
| S10 | Sonarr `season_packs` (missing + upgrade) | M1 Engine | done |
| S11 | Sonarr `shows` missing | M1 Engine | done |
| S12 | Auth core: setup, login, sessions, CSRF, headers | M2 MVP | done |
| S13 | Svelte UI shell + login/setup pages | M2 MVP | done |
| S14 | Apps page (defaults + instances) | M2 MVP | done |
| S15 | Home dashboard (status, stats, caps, run-now, pause) | M2 MVP | done |
| S16 | Log streaming (SSE) + Logs page | M2 MVP | done |
| S17 | Docker image | M2 MVP | done |
| S18 | Lidarr strategies | M3 Breadth | done |
| S19 | Readarr strategies | M3 Breadth | skip |
| S20 | History API + page + retention | M3 Breadth | done |
| S21 | Settings page + state summary/reset | M3 Breadth | done |
| S22 | Local-bypass & no-login modes | M3 Breadth | done |
| S23 | User page + TOTP 2FA | M3 Breadth | done |
| S24 | Swaparr engine | M4 Ops | done |
| S25 | Swaparr API + page | M4 Ops | done |
| S26 | Scheduler engine + API | M4 Ops | done |
| S27 | Scheduling page | M4 Ops | done |
| S28 | OpenAPI, integration tests, hardening pass | M4 Ops | done |
| S29 | SABnzbd: instances, queue, pause/resume | M5 Download clients | done |
| S30 | SABnzbd primary instance, queue on Home | M5 Download clients | done |
| S31 | Remove Swaparr | M5 Download clients | done |
| S32 | SABnzbd download stats on Home | M5 Download clients | done |
| S33 | *arr library counts on Home | M5 Download clients | done |
| S34 | Scheduling tabs and add modal | M5 Download clients | done |
| S35 | Settings tabs | M5 Download clients | done |
| S36 | App page tabs | M5 Download clients | done |
| S37 | History tabs | M5 Download clients | done |
| S38 | Standard form controls and UI polish | M5 Download clients | done |
| S39 | GitHub and Docker Hub links in the sidebar | M5 Download clients | done |
| S40 | User page tabs and modals | M5 Download clients | done |
| S41 | README, screenshots and contributing guide | M5 Download clients | done |
| S42 | Chunkier progress bars | M5 Download clients | done |
| S43 | Overview and History tabs on Home app cards | M5 Download clients | done |
| S44 | Home card tab styling | M5 Download clients | done |
| S45 | Compact tables with row hover | M5 Download clients | done |
| S46 | Instance row hover on Home | M5 Download clients | done |
| S47 | Single-instance app cards carry status in the title | M5 Download clients | done |
| S48 | Display name "RnHuntarr", UI hosting test fix | M5 Download clients | done |
| S49 | SABnzbd history tab on the Home card | M5 Download clients | done |
| S50 | Daily download limit | M5 Download clients | done |
| S51 | Home card hover, daily limit bar on the SABnzbd card | M5 Download clients | done |
| S52 | History entries link to the *arr app | M5 Download clients | done |
| S53 | Backfill history links for older rows | M5 Download clients | done |
| S54 | Hourly searches bar split by missing and upgrade | M5 Download clients | done |
| S55 | Sonarr automatic import from a folder | M5 Download clients | done |
| S56 | Radarr and Lidarr automatic import | M5 Download clients | done |
| S57 | Logs tab on the Home app cards | M5 Download clients | done |
| S58 | Whole-card hover, delete SABnzbd history entries | M5 Download clients | done |
| S59 | Upgrades tab on the Home app cards | M5 Download clients | done |
| S60 | Primary *arr instance, compact Home cards | M5 Download clients | done |
| S61 | Light theme | M5 Download clients | done |
| S62 | SABnzbd History tab count | M5 Download clients | done |
| S63 | Sonarr library page | M5 Download clients | done |
| S64 | Radarr library page | M5 Download clients | done |
| S65 | Lidarr library page | M5 Download clients | done |
| S66 | Library cover-art galleries | M5 Download clients | done |
| S67 | Library monitored toggles | M5 Download clients | done |
| S68 | Open library items in the *arr | M5 Download clients | done |
| S69 | Hide unmonitored library items | M5 Download clients | done |
| S70 | Sonarr episode actions | M5 Download clients | done |
| S71 | Radarr movie actions | M5 Download clients | done |
| S72 | Lidarr album actions | M5 Download clients | done |
| S73 | Sonarr episode file quality and size | M5 Download clients | done |
| S74 | Season quick links | M5 Download clients | done |
| S75 | Log the cause of *arr connection errors | M5 Download clients | done |
| S76 | Radarr movie file quality and size | M5 Download clients | done |
| S77 | Sonarr interactive search | M5 Download clients | done |
| S78 | Season count on show posters | M5 Download clients | done |
| S79 | Radarr interactive search | M5 Download clients | done |
| S80 | Sortable release list | M5 Download clients | done |
| S81 | Lidarr interactive search | M5 Download clients | done |
| S82 | Sonarr release calendar | M5 Download clients | done |
| S83 | Radarr release calendar | M5 Download clients | done |
| S84 | Lidarr release calendar | M5 Download clients | done |
| S85 | Calendar link on every library page | M5 Download clients | done |
| S86 | Global search | M5 Download clients | done |
| S87 | Automatic and manual search on Upgrades rows | M5 Download clients | done |

The MVP for spec §20 phase 1 is complete after S17. Phase 2 = M3, phase 3 = M4.

## Conventions (apply to every slice)

- **Layout:** `src/RnHuntarr` (ASP.NET Core host + engine), `tests/RnHuntarr.Tests` (xUnit), `ui/` (Svelte 5 + Vite, built into the host's `wwwroot`). Split into more projects only when it pays off.
- **Branch:** `slice/SNN-short-name`. Commit messages cite requirement IDs.
- **Tests:** every new piece of non-trivial logic gets xUnit tests (OPS-06). Use recorded *arr JSON fixtures in `tests/Fixtures/<app>/` with a fake `HttpMessageHandler`, and a fake clock (`TimeProvider`) for anything time-based.
- **Definition of done:** `dotnet build` with no warnings, `dotnet test` green, `npm run build` (once `ui/` exists) green, this file's status and Notes updated, and the spec updated if behaviour was decided or changed.
- **No upstream code** (OPS-07): implement from the spec only.
- **Two migrations per model change** (DB-13): one per context, same name:
  `dotnet ef migrations add <Name> --project src/RnHuntarr --context HuntarrDb --output-dir Data/Migrations` and
  `dotnet ef migrations add <Name> --project src/RnHuntarr --context MariaDbHuntarrDb --output-dir Data/Migrations/MariaDb`. Fix
  `defaultValue:` and hand-written `Sql(...)` in both (MariaDB quotes with backticks; `key`, `primary` and `user` are
  reserved). Key or index strings need a length in `MariaDbHuntarrDb.KeyLengths`. A test fails when either is missing.

---

## M0 — Foundation

### S01 Solution scaffold, health, CI
- **Spec:** ARCH-01, ARCH-04, ARCH-07, OPS-07, `/ping`, `/api/system/info`
- **Build:** .NET 10 solution with the layout above. Config dir from `CONFIG_DIR` (default `/config`, `./config` in Development). Port from `PORT` (default 9705). `GET /ping` → `{"status":"OK"}`. `GET /api/system/info` → version, server time, TZ, uptime. GitHub Actions workflow: build + test. `.editorconfig`, `.gitignore`. Pick a LICENSE (ask the owner; OPS-07).
- **Done when:** `dotnet run` serves `/ping`; CI runs on PRs.

### S02 SQLite schema, migrations, settings model + validation
- **Spec:** ARCH-08, §5.1–5.3, CFG-01, CFG-02, SEC-11
- **Build:** SQLite at `{CONFIG_DIR}/rn-huntarr.db` with versioned migrations (EF Core recommended; record the choice in Notes). Tables: `general_settings`, `swaparr_settings`, `app_defaults`, `instances` (all §5.1 keys + app-specific keys, `deleted_at`). Typed settings records with built-in defaults and range validation that returns field-level errors. Seed defaults on first run. Writes are transactional.
- **Done when:** unit tests cover every range in §5 and the default fallback (CFG-02); a fresh start creates the DB.

### S03 Logging
- **Spec:** LOG-01, LOG-02, LOG-05, CFG-10, `debug_mode`
- **Build:** Serilog, one file per app plus `rn-huntarr.log` under `{CONFIG_DIR}/logs/`, plus stdout. Line format per LOG-01, with the instance name on each line. Rotate at 10 MB, keeping 5 files. A redaction enricher masks API keys. Level switch (`LoggingLevelSwitch`) driven by `debug_mode`.
- **Done when:** a test proves redaction; toggling debug changes the level without restart.

### S04 Settings & instance API
- **Spec:** §16 settings/apps/instances rows, CFG-04, CFG-05, CFG-06 (signal only), CFG-07, HUNT-12, STATE-08, SEC-07, SEC-11
- **Build:** `GET/PUT /api/settings/general`, `GET/PUT /api/settings/swaparr`, `GET/PUT /api/apps/{app}/defaults`, `GET/POST /api/apps/{app}/instances`, `GET/PUT/DELETE /api/instances/{id}`. Validation errors are 400 with field errors. The API key is never returned (only `has_api_key`). Enforce max 9 instances, unique name, and unique `api_url` per app. Delete is a soft delete: it removes state, strikes and stats but keeps history. Publish a "settings changed" in-process event for S06.
- **Done when:** API tests cover create/update/delete, duplicate URL, the 10th instance, and key masking. No auth yet; the API is local dev only until S12.

### S05 *arr HTTP client + test connection
- **Spec:** HUNT-04, HUNT-24, HUNT-25, HUNT-26, §8.2, SEC-09, `POST /api/instances/test-connection`
- **Build:** a typed `ArrClient` per instance (API version by app: v3 Sonarr/Radarr, v1 Lidarr/Readarr). It sends `X-Api-Key` and a User-Agent, and honours `api_timeout` and `ssl_verify` (named `HttpClient` handlers for verify on/off). Helpers:
  - `GetSystemStatus`
  - `GetQueueSize`
  - `GetPaged<T>` with retry/back-off
  - `PostCommand`
  - `WaitForCommand`, which polls and is cancellable

  The test-connection endpoint accepts http/https only and maps errors to friendly messages (DNS, refused, 401, 403, 404, 5xx, timeout). With `instance_id`, it reuses the stored key.
- **Done when:** fixture tests cover the error mapping, paging retry, and command poll outcomes.

## M1 — Engine

### S06 Supervisor + instance loop skeleton
- **Spec:** ARCH-02, ARCH-03, ARCH-05, ARCH-06, HUNT-01, HUNT-03, HUNT-04, HUNT-10, HUNT-11, HUNT-13, HUNT-14, HUNT-27, RESET-01, CFG-06, `GET /api/status`, pause/resume endpoints
- **Build:**
  - **Supervisor:** a `BackgroundService` that reconciles loops against enabled instances that have a URL and key. It runs on the settings-changed event and every 15 s, and restarts crashed loops with back-off.
  - **Instance loop:** jitter on start, reload settings, pause gate, connection check, then a hunt step (a no-op hook for now), then record the result and next-cycle time, then an interruptible sleep. Sleep wakes on shutdown, run-now, or a settings change.
  - **In-memory status per instance:** idle/running/sleeping, online, last result, next cycle.
  - **Endpoints:**
    - `POST /api/run-now/{app}` and `POST /api/run-now/instance/{id}`, returning `already_running` when mid-cycle
    - `POST /api/instances/{id}/pause` and `/resume`
    - `GET /api/status`
  - **Shutdown:** clean within 10 s.
- **Done when:** tests use a fake clock and fake client to show start/stop on enable/disable/delete, crash restart, run-now wake, a paused instance idling, and shutdown.

### S07 Hunt bookkeeping
- **Spec:** §7 STATE-01–04, §8.1 CAP-00–03 and CAP-05, HUNT-05–08, HUNT-20–23, HUNT-28, HIST-01 (write), STAT-01 (write), OPS-05
- **Build:**
  - **Tables:** `searched_entities`, `hourly_caps` (`instance_id`, `hour_start`, `commands`, `items`), `history`, `stats`.
  - **`HuntContext`:** one per cycle. Strategies call `CanSendCommand()` and `RecordCommand(items[], operation, displayNames)`. These do the HUNT-23 work in one transaction and enforce the cap before each command.
  - **Shared `CandidateSelector`:** filters monitored, future/undated and recently searched, then random-samples (HUNT-28). It takes an injectable `Random`.
  - **Loop wiring:**
    - HUNT-05: cap gate
    - HUNT-06: queue gate (instance override, else general)
    - HUNT-07/08: missing and upgrade dispatch to the per-app strategy interface
  - **Logging:** warn at 80 % and at 100 % of the cap (CAP-03).
- **Done when:** unit tests cover cap rollover at :00, the cap stopping a batch mid-way, cap override precedence, re-eligibility after N hours, select-after-filter count, and the queue gate including the "error → proceed" case.

### S08 Radarr strategies
- **Spec:** HUNT-RA-1, HUNT-RA-2 (DEF-07), HUNT-22 (`release_type`)
- **Build:** Missing and upgrade strategies. Prefer `wanted/missing` and `wanted/cutoff` when available, falling back to `movie` (+ `qualityprofile` rank calculation with group ids). Verify against current Radarr v5 and note which path was used.
- **Done when:** fixture tests cover each `release_type`, undated movies, and a group-id cutoff. A manual run against a real Radarr triggers a search and shows it in its History.

### S09 Sonarr `episodes`
- **Spec:** HUNT-SN-1, HUNT-SN-4, HUNT-21 (series monitored)
- **Build:** Random-page sampling of `wanted/missing` and `wanted/cutoff` with `includeSeries=true` (max 3 pages). Group by series, one `EpisodeSearch` per series, then wait.
- **Done when:** fixture tests cover the page top-up, unaired upgrades being dropped, and one cap unit per series command.

### S10 Sonarr `season_packs`
- **Spec:** HUNT-SN-2, HUNT-SN-5, DEF-09
- **Build:** Missing: group all wanted/missing into seasons, apply `skip_future`, `SeasonSearch`. Upgrade: sample 10 × `upgrade_count`, group, skip recent seasons. Both record the season key and each episode.
- **Done when:** tests cover a future-only season being excluded and a recently searched season being skipped.

### S11 Sonarr `shows`
- **Spec:** HUNT-SN-3
- **Build:** Shuffle monitored series and inspect at most 50 per cycle. Run an `EpisodeSearch` for the missing aired episodes of each sampled series, and record the series and its episodes.
- **Done when:** tests cover the 50-series inspection cap and the series key in cooldown.

## M2 — MVP (auth, UI, Docker)

### S12 Auth core
- **Spec:** AUTH-01 (Login mode only), AUTH-02, AUTH-03, AUTH-06, OPS-03, SEC-01, SEC-02, SEC-03, SEC-05, SEC-06 (headers/CSP), SEC-08
- **Build:**
  - **Credentials:** a `user` table with password hashing (argon2id or bcrypt).
  - **Sessions:** cookie auth with the Data Protection key ring persisted to `{CONFIG_DIR}/data-protection`. Sessions are persisted, with a 7-day sliding and 30-day absolute lifetime.
  - **Endpoints:** `POST /api/auth/setup` (only when no user exists), `login`, `logout`, `GET /api/auth/mode`.
  - **Request handling:** unauthenticated API → 401; pages → `/login`; open paths are `/ping`, static assets, login and setup.
  - **Protection:** antiforgery token via header on all state-changing requests, a login rate limiter, and security headers + CSP.
  - **Recovery:** `RESET_AUTH=true` handling.
- **Done when:** tests cover setup-once, login and bad login (generic error), 401 vs redirect, CSRF rejection, and the reset flag.

### S13 Svelte UI shell
- **Spec:** UI-01, UI-05, AUTH-02 (wizard UI), AUTH-03 (login UI), SEC-06
- **Build:** `ui/` with Svelte 5 + Vite + TypeScript, built into `wwwroot`. In dev, Vite proxies `/api`. Add a sidebar router, dark theme, responsive layout, and an API client that sends the CSRF header and handles 401. Add the Login page and the Setup wizard (account → auth mode → 2FA placeholder → done). There must be no `{@html}` anywhere.
- **Done when:** the fresh DB → setup → login → empty Home flow works in the browser.

### S14 Apps page
- **Spec:** UI-02, UI-03, UI-06, CFG-01 (field errors shown)
- **Build:** One page per app with an App-defaults form and instance cards:
  - connection fields (write-only key)
  - Test Connection
  - search settings (app-specific modes)
  - Add (prefilled from defaults, or "copy from…") and Remove (with confirmation)
  - a status line
  - Run now and Reset state (Reset state can be wired after S21)

  Save is enabled only when the form is dirty, and leaving with unsaved changes warns. Every field has a tooltip.
- **Done when:** a Sonarr instance can be configured, tested and saved, and its loop starts.

### S15 Home dashboard
- **Spec:** STAT-02, STAT-03, STAT-04, CAP-04, RESET-02, SCHED-05 (Pause/Resume buttons)
- **Build:** `GET /api/stats` and `POST /api/stats/reset`, and `GET /api/hourly-caps`. Home shows one card per app (dimmed if unconfigured) and one row per instance:
  - status (online/offline/disabled/paused) and loop state
  - next cycle
  - hunted/upgraded counts
  - a cap meter that shows the override when one is set
  - Run now, Pause and Resume

  The page polls every 30 s.
- **Done when:** a real cycle visibly updates the counters and the cap meter.

### S16 Log streaming + Logs page
- **Spec:** LOG-03, LOG-04
- **Build:** An SSE endpoint that tails the per-app files. It sends about 5 KB of backlog, an `[APP]` prefix in `all` mode, an instance filter, a 15 s keep-alive, and returns 429 past 10 streams. Logs page: app/instance/level filters, connection indicator, auto-scroll, search with count, clear, and level colouring, all rendered as text.
- **Done when:** lines from a running loop appear live, and the 11th stream gets 429.

### S17 Docker image
- **Spec:** OPS-01, OPS-02, OPS-04, SEC-10
- **Build:** A multi-stage Dockerfile (node build → dotnet publish → runtime image with tzdata and ICU). The entrypoint chowns `/config` to `PUID:PGID` and drops privileges (works with `user:` too). Files are `0600`. Add a healthcheck on `/ping`, a multi-arch build in CI (amd64/arm64), and an example `docker-compose.yml` in the README.
- **Done when:** `docker compose up` → setup wizard on :9705; data survives restart; the process is non-root; idle memory is measured and noted.

## M3 — Breadth

### S18 Lidarr strategies
- **Spec:** HUNT-LI-1, HUNT-LI-2 (DEF-04), HUNT-LI-3, §8.2 v1 queue shape
- **Done when:** fixture tests cover artist and album modes, stats are +1 per album, and the artist and album keys are recorded.

### S19 Readarr strategies
- **Spec:** HUNT-RD-1, HUNT-RD-2, Q-7
- **Note:** if no maintained Readarr image works for testing, propose dropping it (Q-7) instead of shipping untested code.
- **Done when:** fixture tests pass, the UI says "authors per cycle", and the author and book keys are recorded.

### S20 History
- **Spec:** HIST-02, HIST-03, HIST-04, HIST-05, CFG-07 ("(deleted)" names)
- **Build:**
  - **API:** filtering, search, page sizes and clamping, plus a `how_long_ago` field.
  - **Retention:** a daily prune hosted service.
  - **History page:** filters, search, page size, table, pagination, Clear (with confirmation), and empty and loading states.
- **Done when:** tests cover search across instance names, clamping, and the prune.

### S21 Settings page + state management
- **Spec:** UI-04, STATE-05, STATE-06, STATE-07, STAT-02 (reset UI)
- **Build:** `GET /api/state/summary` and `POST /api/state/reset` (all/app/instance), with STATE-07 pruning folded into the daily job. Settings page sections: System, Stateful Management, Security (mode select can be wired in S22), Advanced, and History retention. Also wire "Reset state" on the Apps page.
- **Done when:** a reset at each scope is covered by tests, and the summary numbers match the DB.

### S22 Local-bypass & no-login modes
- **Spec:** AUTH-01 (all modes), AUTH-05, SEC-04, `trusted_proxies`
- **Build:** Configure Forwarded Headers with only `trusted_proxies`. A local-network check covers the listed v4 and v6 ranges, and a request with forwarding headers from an untrusted proxy is never local. The No-login warning appears in the UI; the user menu is hidden in bypass modes; switching back to Login with no user reopens the wizard.
- **Done when:** a table-driven test covers IPs × forwarded-header × trusted-proxy combinations.

### S23 User page + 2FA
- **Spec:** AUTH-04, AUTH-03 (TOTP at login), AUTH-02 (wizard 2FA step)
- **Build:** Change username and password, and set up TOTP (QR code, secret with copy, verify) plus disable (needs password and code). Login asks for the code when 2FA is on.
- **Done when:** tests cover TOTP verify with a clock window, the "2FA required" login response, and disable needing both factors.

## M4 — Ops

### S24 Swaparr engine
- **Spec:** SWAP-01–06, SWAP-09, HUNT-09, DEF-08, DEF-15, D-12, D-13
- **Build:** Fetch and normalise the queue (v3 and v1 shapes), keep per-instance strikes and removed-items tables, apply the SWAP-05 decision table, and support dry run. Write history (app `swaparr`) and the `removed` stat. It runs at the end of each cycle even when hunting was gated, and not when paused.
- **Done when:** a table-driven test covers every SWAP-05 branch plus the grace timer, re-remove, and dry run.

### S25 Swaparr API + page
- **Spec:** SWAP-07, SWAP-08, UI-06
- **Done when:** the status table shows tracked items per instance, the opt-in toggle works, and reset (one/all) works with confirmation.

### S26 Scheduler engine + API
- **Spec:** SCHED-01–07, SCHED-09, CAP-05, D-11, `DELETE /api/instances/{id}/cap-override`
- **Build:** A schedules table with validated CRUD. A 60 s hosted service fires each entry inside its [time, time+4 min) window, at most once per day, with the last-fired date persisted. Actions: pause, resume, `api-N` sets `cap_override`, and `restore-cap` clears it. Targets: global, app, or instance. The persisted execution log keeps the last 50 runs. Times use the TZ.
- **Done when:** fake-clock tests cover the window, no double fire across a restart, each action × target, and that `enabled` is untouched (DEF-02).

### S27 Scheduling page
- **Spec:** SCHED-08, SCHED-09, SCHED-02 (UI shows override vs configured)
- **Done when:** a schedule can be added and deleted, the execution history shows, and server time and zone appear next to the pickers.

### S28 OpenAPI, integration tests, hardening
- **Spec:** §16 (`/api/openapi.json`), OPS-06 (Testcontainers), §14.1 checklist, OPS-04
- **Build:** Generate OpenAPI (Microsoft.AspNetCore.OpenApi). Add Testcontainers tests that hunt against real Sonarr/Radarr/Lidarr (and Readarr if kept). Walk through SEC-01..11 and DEF-01..15, ticking each off with the test or code that covers it. Check memory with 36 instances.
- **Done when:** the checklist is committed below with every item ticked.

#### S28 checklist (§14.1 and §15)

Security (§14.1):
- [x] **SEC-01** Random key ring made on first run in `{CONFIG_DIR}/data-protection` (Auth.cs). Test `AuthTests.Sessions_survive_a_restart_because_the_key_ring_is_persisted`.
- [x] **SEC-02** bcrypt (cost 12, SHA-384 pre-hash), username stored in clear. Test `AuthTests.Setup_creates_the_account_once_and_signs_in` (asserts `$2…` hash).
- [x] **SEC-03** Signed, self-contained session cookies that survive restarts; 7-day sliding, 30-day absolute lifetime, ended by the security stamp. Tests `Sessions_survive_a_restart…`, `Session_slides_for_seven_days_but_ends_after_thirty`, `Session_ends_after_seven_idle_days`, `Logout_ends_the_session`, `UserApiTests.Changing_the_password…ends_other_sessions`.
- [x] **SEC-04** Forwarding headers only from `trusted_proxies`. Tests `ClientAddressTests` (26 rows), `AuthModeTests.Local_bypass_lets_only_local_clients_in`.
- [x] **SEC-05** Antiforgery header on every non-GET (login and setup too); no CORS configured at all. Tests `State_changing_requests_need_a_valid_csrf_header`, `No_login_lets_everyone_in_and_state_changes_still_need_the_csrf_header`.
- [x] **SEC-06** Strict CSP plus nosniff, DENY framing, Referrer-Policy, Permissions-Policy, COOP. No HTML rendering from strings in the UI. Tests `Responses_carry_security_headers`, `UiSourceTests.The_ui_never_renders_html_from_strings`. Checked in the browser with a `<img onerror>` name (S25).
- [x] **SEC-07** API keys never leave the server (`has_api_key` only). Test `SettingsApiTests.Api_key_is_never_returned`.
- [x] **SEC-08** Login, setup and account changes limited to 5 per minute per client; one message for a wrong user or password; 2FA hinted only after a right password. Tests `Login_is_rate_limited`, `Login_accepts_the_account_and_rejects_others_with_one_message`, `UserApiTests.Login_asks_for_the_code_once_two_factor_is_on`.
- [x] **SEC-09** Test connection probes only http/https and returns sanitised errors (`ArrErrors`). Tests `TestConnectionTests.Only_http_and_https_are_probed`, `Wrong_app_fails`.
- [x] **SEC-10** Non-root through PUID/PGID + setpriv, umask 077, refuses uid 0. Checked by hand in S17 (uid 1000, files 0600) and again in S28's memory run. Shortcut: no automated container test; add one to the docker CI job if the entrypoint changes.
- [x] **SEC-11** Every input validated server-side with §5 ranges. Tests `SettingsValidationTests.*`, `SettingsApiTests.General_put_rejects_invalid_input_with_field_errors`, `Update_validates_ranges_and_app_modes`, `ScheduleApiTests.Rejects_invalid_entries`, `UserApiTests`, `AuthTests.Setup_validates_username_and_password`.

Upstream defects not to repeat (§15):
- [x] **DEF-01** Per-item expiry is checked at selection; one store. Test `HuntBookkeepingTests.Item_is_eligible_again_after_research_after_hours`.
- [x] **DEF-02** The scheduler uses `paused`, never `enabled`. Test `SchedulerTests.Each_action_changes_exactly_its_targets_and_never_enabled`.
- [x] **DEF-03** Instance targets work. The same test (`instance:C` rows), plus `Problems_are_logged_as_runs` for a deleted instance.
- [x] **DEF-04** One increment per item searched. Tests `A_command_records_state_history_stats_and_cap_together`, `LidarrStrategyTests.Album_mode_sends_one_album_search_and_counts_each_album`, `Artist_mode_searches_each_artist_and_counts_its_albums`.
- [x] **DEF-05** The cap is checked before every command and counts commands. Tests `Cap_stops_a_batch_midway_and_counts_commands_not_items`, `Step_stops_midway_when_the_cap_runs_out`.
- [x] **DEF-06** Every *arr call goes through `ArrClientFactory.Create`, which picks the verified or unverified client from `ssl_verify`: hunts, Swaparr and test connection. Test `TestConnectionTests.Ssl_verify_off_uses_the_unverified_client`.
- [x] **DEF-07** A quality-group cutoff counts as one rank. Tests `RadarrStrategyTests.Upgrade_fallback_handles_a_group_cutoff`, `Ranks_give_group_members_and_the_group_id_one_rank`.
- [x] **DEF-08** Swaparr strikes are kept per instance (key: instance + queue id). Schema in `HuntarrDb`; tests `SwaparrRunTests.*`.
- [x] **DEF-09** Season packs follow the future filter and processed state. Tests `Season_packs_missing_leaves_out_a_season_with_only_unaired_episodes`, `Season_packs_missing_skips_a_recently_searched_season`, `Season_packs_upgrade_skips_a_recently_searched_season`.
- [x] **DEF-10** Whisparr/Eros are deferred (D-20). Every wanted list we read is paged or sampled from random pages (`ArrClient.GetPage`/`GetAllPages`); Swaparr reads every queue page (`SwaparrRunTests.Reads_every_page_of_the_queue`).
- [x] **DEF-11** Settings live in SQLite, are validated, and are written in one transaction per request. History is one row per entry. Tests `DatabaseTests`, `SettingsApiTests`.
- [x] **DEF-12** Logs roll at 10 MB, keeping 5 files (Logging.cs, LOG-02). History and state are pruned daily. Tests `HistoryTests.Prune_removes_entries_older_than_the_retention`, `StateTests.Prune_drops_rows_older_than_the_cooldown_or_30_days`.
- [x] **DEF-13** One implementation: minimal-API endpoint files, one Svelte page per route. The last placeholder route (Scheduling) was replaced in S27.
- [x] **DEF-14** Named `max_download_queue_size`. Tests `Step_queue_gate_uses_instance_value_else_general`.
- [x] **DEF-15** Swaparr runs after a gated hunt. Test `SwaparrRunTests.The_hunt_step_runs_swaparr_even_when_the_hourly_cap_stopped_the_hunt`.

Also in S28:
- [x] **§16 OpenAPI** `/api/openapi.json` (Microsoft.AspNetCore.OpenApi, behind sign-in). Tests `OpenApiTests`.
- [x] **OPS-06** `ArrIntegrationTests` (Testcontainers; runs only with `RNH_INTEGRATION=1`, as in the new CI `integration` job) against Sonarr 4.0.20, Radarr 7.0.3 and Lidarr 3.1.6. Each test covers: system status, queue size, the Swaparr queue read, a real command waited to completion, and a full hunt step + Swaparr cycle with no errors or warnings. All three passed locally.
- [x] **OPS-04** Docker image with 27 instances (3 apps × 9; Readarr dropped, D-20), all cycling every 60 s against an unreachable host, with Swaparr on, after 4 minutes: **112.8 MiB** container memory (`docker stats`), CPU about 0.4–0.5 %, process uid 1000, `/config` files 0600. With ASP.NET's default Server GC it was 131 MiB, so the app now uses workstation, non-concurrent GC (csproj). Process RSS, which counts the shared runtime files, is 187 MB.

## M5 — Download clients

### S29 SABnzbd
- **Spec:** SAB-01–05, D-27, §16 `/api/sabnzbd/*`, UI-01
- **Build:** `sabnzbd_instances` table with CRUD and test connection; `SabnzbdClient` (queue, pause/resume queue or item); queue and pause/resume endpoints; Apps → SABnzbd page.
- **Done when:** fake-HTTP tests cover CRUD and validation, queue parsing, error messages, pause/resume queries and the SSL client choice; checked in the browser against a real SABnzbd.

### S30 SABnzbd primary instance, queue on Home
- **Spec:** SAB-03, SAB-05, SAB-06, D-28
- **Build:** `primary` column and `POST /api/sabnzbd/instances/{id}/primary`; queue moved out of the Apps card into `SabnzbdQueue.svelte`, shown on Home for the primary.
- **Done when:** tests cover first-is-primary, Make primary, saves ignoring `primary`, and promotion on delete; Home and the Apps page checked in the browser.

### S31 Remove Swaparr
- **Spec:** D-29 (supersedes §5.3, §9, HUNT-09, D-12, D-23, D-24)
- **Build:** delete the Swaparr engine, endpoints, page, settings, per-instance opt-in, log file and tables (migration `RemoveSwaparr`).
- **Done when:** no Swaparr code, route or UI remains; build, tests and UI build are clean; Home, History and Logs checked in the browser.

### S32 SABnzbd download stats on Home
- **Spec:** SAB-07, D-30
- **Build:** `SabnzbdClient.GetStats` (`mode=server_stats`), `GET /api/sabnzbd/instances/{id}/stats`, and a Today / This week / This month / All time row at the bottom of `SabnzbdQueue.svelte`.
- **Done when:** tests cover reading the totals and failures; the row checked in the browser.

### S33 *arr library counts on Home
- **Spec:** STAT-05, D-31
- **Build:** `GET /api/library-stats` (missing, cutoff unmet, upcoming, queue per instance) and a stats row under each instance on the Sonarr / Radarr / Lidarr Home cards.
- **Done when:** tests cover the counts, missing endpoints and failures; the rows checked in the browser.

### S34 Scheduling tabs and add modal
- **Spec:** SCHED-10, D-32
- **Build:** Schedules / History tabs on `Scheduling.svelte`; the add form moves into a static modal opened from the page header.
- **Done when:** UI build and svelte-check are clean; tabs, Add, Cancel, close, Escape and backdrop click checked in the browser.

### S35 Settings tabs
- **Spec:** UI-07, D-33
- **Build:** `components/Tabs.svelte`; General / Search state / Security / Advanced tabs on `Settings.svelte`; Scheduling switched to the shared component.
- **Done when:** UI build and svelte-check are clean; switching tabs, the error marker and saving edits from two tabs checked in the browser.

### S36 App page tabs
- **Spec:** UI-08, D-34
- **Build:** instance tabs plus App defaults on `AppPage.svelte`; instance tabs on `Sabnzbd.svelte`; Add buttons in the page headers.
- **Done when:** UI build and svelte-check are clean; first-tab selection, add, save, remove and the SABnzbd tabs checked in the browser.

### S37 History tabs
- **Spec:** HIST-06
- **Build:** All / Sonarr / Radarr / Lidarr tabs on `History.svelte` replacing the App select.
- **Done when:** UI build and svelte-check are clean; each tab's rows, the empty tab and the Clear scope checked in the browser.

### S38 Standard form controls and UI polish
- **Spec:** UI-09, D-35
- **Build:** one control system in `app.css`; remove page-level copies (Settings textarea, Scheduling labels and checks, User/Defaults/Scheduling headings).
- **Done when:** UI build and svelte-check are clean; Setup, Home, an app page, SABnzbd, Settings, Scheduling (modal), Logs and User checked in the browser, desktop and phone width.

### S39 GitHub and Docker Hub links in the sidebar
- **Spec:** UI-10
- **Build:** two muted links above the user block in `Layout.svelte`.
- **Done when:** UI build is clean; links and their targets checked in the browser.

### S40 User page tabs and modals
- **Spec:** UI-11, UI-12, D-36
- **Build:** `components/Modal.svelte` (Scheduling moved onto it); Account / Two-factor tabs on `User.svelte` with each change in a modal.
- **Done when:** UI build and svelte-check are clean; username change (wrong and right password), 2FA on and off, Escape, and the Scheduling modal checked in the browser.

### S41 README, screenshots and contributing guide
- **Build:** README with the AI-written banner, supported apps, features, screenshots and a short quick start; `CONTRIBUTING.md`; screenshots in `docs/images`.
- **Done when:** the README renders on GitHub and every link and image path resolves.

### S42 Chunkier progress bars
- **Spec:** UI-09
- **Build:** one `.bar` style in `app.css` (0.75 rem track, rounded fill with a small minimum width, width transition) used by the hourly cap meters and the SABnzbd queue; README screenshots retaken.
- **Done when:** UI build is clean; bars checked in the browser at 0 %, partial and near-full.

### S43 Overview and History tabs on Home app cards
- **Spec:** STAT-06, D-37
- **Build:** `HistoryTable.svelte` (from the History page), `AppHistory.svelte`, a `prefix` prop on `Tabs.svelte`, tabs on each configured app card in `Home.svelte`.
- **Done when:** UI build and svelte-check are clean; lazy load, paging, empty state, unique ids, unconfigured cards and the History page checked in the browser, desktop and phone width.

### S44 Home card tab styling
- **Spec:** STAT-06, UI-09
- **Build:** card tabs in `app.css` become a compact segmented control (selected tab tinted with the accent); the first instance row in a card panel loses its top border.
- **Done when:** UI build is clean; tabs, keyboard focus and the single rule checked in the browser.

### S45 Compact tables with row hover
- **Spec:** UI-09
- **Build:** global table rules in `app.css`: 0.875 rem text, tighter cell padding, small uppercase muted headers, a subtle row hover, no rule under the last row; README screenshots retaken.
- **Done when:** UI build is clean; History, Home card history and the SABnzbd queue checked in the browser.

### S46 Instance row hover on Home
- **Spec:** UI-09
- **Build:** `.instance-row` gets the table row hover; it bleeds 0.5 rem past the content (negative margin, matching padding) so text stays where it was.
- **Done when:** UI build is clean; hover checked in the browser.

### S47 Single-instance app cards carry status in the title
- **Spec:** UI-09
- **Build:** in `Home.svelte`, an app with one instance shows its status badge, next cycle and totals in the card header (title linked to the app page, instance name added when it differs) and its row drops the name/status and numbers columns (`.instance-row.solo`); `.app-card:not(.sab) h2 a` is plain text colour; README Home screenshot retaken.
- **Done when:** UI build is clean; single- and multi-instance cards checked in the browser.

### S48 Display name "RnHuntarr", UI hosting test fix
- **Spec:** UI-09, OPS-06
- **Build:** user-facing text says "RnHuntarr" (page title, sidebar brand, setup heading, messages, OpenAPI title, TOTP issuer, start-up log line, README/CONTRIBUTING/SPEC prose); `TestApp` applies the `webroot` setting to the environment; all README screenshots retaken.
- **Done when:** `dotnet test` and the UI build are green; the hosting tests fail with a fixture title the built `index.html` does not have, before the fix, and pass after it.

### S49 SABnzbd history tab on the Home card
- **Spec:** SAB-08
- **Build:** `SabnzbdClient.GetHistory` (`mode=history&start&limit`), `GET /api/sabnzbd/instances/{id}/history?page=&page_size=`, `tests/Fixtures/sabnzbd/history.json`, `SabnzbdHistory.svelte`, Queue/History tabs in `SabnzbdQueue.svelte`.
- **Done when:** `dotnet test` and the UI build are green; paging, status badges and switching tabs checked in the browser against a stand-in SABnzbd.

### S50 Daily download limit
- **Spec:** LIMIT-01..03, D-38
- **Build:** `general.daily_download_limit_gb` (migration `DailyDownloadLimit`, default 0), `Engine/DailyDownloadLimit.cs` (singleton) checked first in `HuntStep`, `GET /api/sabnzbd/daily-limit`, a Downloads section on Settings → General with today's total, README feature line.
- **Done when:** `dotnet test` and the UI build are green; off by default, sum of enabled instances, no SABnzbd calls once reached until the next day, raising the limit re-checks, unreadable SABnzbd fails open, and the hunt step sends nothing once reached, all covered by tests; the Settings section checked in the browser.

### S51 Home card hover, daily limit bar on the SABnzbd card
- **Spec:** LIMIT-03
- **Build:** `.app-card:hover` lightens the border and adds a shadow; `SabnzbdQueue.svelte` reads `GET /api/sabnzbd/daily-limit` with the minute stats refresh and, while a limit is set, shows a bar under the card title (green, amber from 80%, red once reached with the resume time); the `DailyLimit` type moves to `lib/sabnzbd.ts`.
- **Done when:** the UI build is clean; hover and the bar at 5 GB, 1 GB (reached) and 0 (hidden) checked in the browser.

### S52 History entries link to the *arr app
- **Spec:** HIST-01, HIST-02, HIST-07
- **Build:** `HistoryItem.Link` and `history.link_path` (migration `HistoryLinkPath`) set by the strategies from `series.titleSlug`, `movie.titleSlug` and `artist.foreignArtistId`; `GET /api/history` adds `link` (instance URL + path); `HistoryTable.svelte` makes the name a new-tab link.
- **Done when:** `dotnet test` and the UI build are green; link paths covered in the Sonarr (episodes, season packs, shows), Radarr and Lidarr (artist, album) strategy tests and the endpoint join in `HistoryTests`; the History page and a Home card History tab checked in the browser.

### S53 Backfill history links for older rows
- **Spec:** HIST-07, HIST-08
- **Build:** `IHuntStrategy.Links` (default: none) in the Sonarr, Radarr and Lidarr strategies; `HuntStep.BackfillLinks` before the hunt; `""` marks a row looked up with no result, and the history endpoint treats it as no link; upgrade link assertions in the strategy tests; `HistoryLinkTests`.
- **Done when:** `dotnet test` is green; each app's lookup, the episode batching, the once-only backfill and a failed lookup (rows kept, hunt carries on) covered by tests.

### S54 Hourly searches bar split by missing and upgrade
- **Spec:** CAP-04, CAP-06
- **Build:** `hourly_caps.upgrade_commands` / `upgrade_items` (migration `HourlyCapUpgrades`) counted in `HuntContext.RecordCommand`; `GET /api/hourly-caps` adds `upgrade_commands_this_hour` / `upgrade_items_this_hour`; the Home bar (`.bar.split`) has missing, upgrade and remaining segments, each with a tooltip.
- **Done when:** `dotnet test` and the UI build are green; the split counts and the endpoint fields covered by tests; the three tooltips checked in the browser.

### S55 Sonarr automatic import from a folder
- **Spec:** IMPORT-01, IMPORT-02, IMPORT-03
- **Build:** `instances.import_path` (migration `InstanceImportPath`), Sonarr-only validation; `import_path` in `/api/status`; `POST /api/instances/{id}/import` in `EngineEndpoints`; an "Import folder" field on Sonarr instance cards; the import button on Home rows; `ImportTests`.
- **Done when:** `dotnet test` and the UI build are green; the command sent, the 409/404/502 cases and the Sonarr-only rule covered by tests; the button checked in the browser.

### S56 Radarr and Lidarr automatic import
- **Spec:** IMPORT-01, IMPORT-02, IMPORT-03
- **Build:** `Instance.ImportCommands` maps each app to its scan command (validation and the endpoint both use it); the Import folder field on every instance card, with an app-specific example; README feature line; `ImportTests` covers Radarr, Lidarr and the Readarr rejection.
- **Done when:** `dotnet test` and the UI build are green; README screenshots retaken with import folders set.

### S57 Logs tab on the Home app cards
- **Spec:** ALOG-01, ALOG-02, STAT-06
- **Build:** `Arr/ArrLogEndpoints.cs` (`GET /api/instances/{id}/arr-logs`); `components/ArrLogs.svelte` as the third card tab, mounted only while open; `ArrLogTests`.
- **Done when:** `dotnet test` and the UI build are green; v3 and v1 paths, `after`, and the 404/409/502 cases covered by tests; loading, following new lines, switching instance and stopping on tab close checked in the browser.

### S58 Whole-card hover, delete SABnzbd history entries
- **Spec:** SAB-09
- **Build:** `.app-card:hover` tints the whole card; the instance-row hover and table-row hover inside cards are gone. `SabnzbdClient.DeleteHistory`; `DELETE /api/sabnzbd/instances/{id}/history/{item_id}` through a shared `Act` helper (also used by pause/resume); a trash `IconButton` (new `danger` hover) per History row and a `Modal` to confirm.
- **Done when:** `dotnet test` and the UI build are green; the delete call, a refusal and an unknown instance covered in `SabnzbdTests`; hover, Cancel and Delete checked in the browser.

### S59 Upgrades tab on the Home app cards
- **Spec:** UPG-01, UPG-02, STAT-05, STAT-06
- **Build:** `IHuntStrategy.Upgrades` / `Ignore` per app (sharing each strategy's cutoff query), `ArrClient.Put`, `Engine/UpgradeEndpoints.cs`; `components/ArrUpgrades.svelte` as a card tab with a `Modal` to confirm; "Cutoff unmet" relabelled "Upgrades"; `UpgradeTests`.
- **Done when:** `dotnet test` and the UI build are green; the list filters, links, the three unmonitor calls and the error cases covered by tests; search, sort, paging, links and Ignore checked in the browser.

### S60 Primary *arr instance, compact Home cards
- **Spec:** HOME-01, HOME-02, STAT-03, STAT-05, RESET-02, UPG-01
- **Build:** `Instance.Primary` + `InstancePrimary` migration, `POST /api/instances/{id}/primary`, `primary` in `/api/status`; Make primary on `InstanceCard`; Home cards rebuilt around the primary instance with all actions in the header and the stats as a `.card-foot`; SABnzbd stats moved to its footer; `.bar` border; row hover in cards; Upgrades pager as icons with a total.
- **Done when:** `dotnet test` and the UI build are green; the primary rules covered in `SettingsApiTests`; cards, footer, bars, hovers, Upgrades pager and Make primary checked in the browser.

### S61 Light theme
- **Spec:** UI-13, UI-05
- **Build:** a `:root[data-theme='light']` palette in `app.css`; the last hard-coded colours (good, upgrade, tooltip, badge borders) moved to variables; `lib/theme.svelte.ts` keeps the choice in `localStorage`; a Light mode / Dark mode button in the sidebar footer.
- **Done when:** the UI build is green; both themes and the saved choice checked in the browser.

### S62 SABnzbd History tab count
- **Spec:** SAB-10
- **Build:** a `counts` prop on `Tabs` (a number pill while above zero); `SabnzbdQueue` reads the history total with its minute stats poll; `SabnzbdHistory` reports the total after each load through `ontotal`.
- **Done when:** the UI build is green; the pill and its update after a delete checked in the browser.

### S63 Sonarr library page
- **Spec:** LIB-01, LIB-02
- **Build:** `SonarrLibraryEndpoints` (series and per-series episodes, Sonarr only); `SonarrLibrary.svelte` at `/sonarr/<id>`; a same-tab `IconButton` on the Sonarr Home card (`sameTab` prop).
- **Done when:** `SonarrLibraryTests` pass; the page, show and season expand, and filter checked in the browser.

### S64 Radarr library page
- **Spec:** LIB-03, LIB-04
- **Build:** the movies endpoint in `LibraryEndpoints` (renamed from `SonarrLibraryEndpoints`, the instance check now takes the app); `RadarrLibrary.svelte` at `/radarr/<id>`; the Home card link for Radarr too.
- **Done when:** `LibraryTests` (renamed from `SonarrLibraryTests`) pass; the page checked in the browser.

### S65 Lidarr library page
- **Spec:** LIB-05, LIB-06
- **Build:** artist and album endpoints in `LibraryEndpoints`; `LidarrLibrary.svelte` at `/lidarr/<id>`; the Home card link now on every app card.
- **Done when:** `LibraryTests` pass; the page and album expand checked in the browser.

### S66 Library cover-art galleries
- **Spec:** LIB-07
- **Build:** `ArrClient.GetFile` (raw bytes; `Send` now takes a body reader); detail, tracks and cover endpoints in `LibraryEndpoints`; `PosterTile` and `LibraryHead` components and `lib/library.ts`; eight pages under `pages/library/` replacing the three list pages; App routes up to two numeric segments after the instance id.
- **Done when:** `LibraryTests` pass (details, tracks, cover proxy incl. fallback and rejects); every level clicked through in the browser for all three apps; the filter survives going back.

### S67 Library monitored toggles
- **Spec:** LIB-08
- **Build:** five `PUT …/monitored` endpoints in `LibraryEndpoints` (read the item as JSON, flip the flag, put it back); `MonitorToggle` on the five detail pages; a Browse library link on `InstanceCard`.
- **Done when:** `LibraryTests` pass (each toggle puts back the item with only the flag changed; missing value and unknown season rejected); toggles and the link checked in the browser.

### S68 Open library items in the *arr
- **Spec:** LIB-09
- **Build:** `link` on the series, movie and artist detail records and the album list items in `LibraryEndpoints`; `LibraryHead` takes `link` and shows the open button beside the title.
- **Done when:** `LibraryTests` check each link; the buttons checked in the browser on all five pages.

### S69 Hide unmonitored library items
- **Spec:** LIB-10
- **Build:** `lib/libraryPrefs.svelte.ts` (the setting in localStorage, `visible()`); `UnmonitoredToggle` on the three top galleries beside the filter and above the seasons and albums galleries.
- **Done when:** UI build passes; hiding and showing checked in the browser, and the setting survives a reload.

### S70 Sonarr episode actions
- **Spec:** LIB-11
- **Build:** episode monitor, file delete and search endpoints in `LibraryEndpoints` (`SonarrEpisode` gains `EpisodeFileId`); `SonarrSeason.svelte` gets Monitored and action columns and a delete modal; `MonitorToggle` gains a bare-checkbox mode.
- **Done when:** `LibraryTests` pass (monitor body, delete reads the file id and refuses episodes without a file, search command); each action checked in the browser.

### S71 Radarr movie actions
- **Spec:** LIB-12
- **Build:** movie file delete and search endpoints in `LibraryEndpoints` (`RadarrMovieFile` gains `Id`); search and delete buttons and a delete modal on `RadarrMovie.svelte`.
- **Done when:** `LibraryTests` pass (delete reads the file id and refuses movies without a file, search command); both actions checked in the browser.

### S72 Lidarr album actions
- **Spec:** LIB-13
- **Build:** album files delete and search endpoints in `LibraryEndpoints`; search and delete icons and a delete modal on `LidarrAlbum.svelte`.
- **Done when:** `LibraryTests` pass (every track file of the album deleted, none → 404, search command); both actions checked in the browser.

### S73 Sonarr episode file quality and size
- **Spec:** LIB-14
- **Build:** the episodes endpoint joins `episodefile?seriesId=` (`SonarrEpisodeFile`); a File column on `SonarrSeason.svelte`.
- **Done when:** `LibraryTests` pass (quality and size on an episode with a file, none without); the column checked in the browser.

### S74 Season quick links
- **Spec:** LIB-15
- **Build:** a season link row on `SonarrSeason.svelte` from the series' seasons it already loads; the specials-last sort moved to `bySeason` in `lib/library.ts`, shared with the show page.
- **Done when:** UI build passes; switching seasons checked in the browser.

### S75 Log the cause of *arr connection errors
- **Spec:** LOG-06
- **Build:** `ArrClient.Send` logs transport failures (no status code) with their exception chain before rethrowing.
- **Done when:** `ArrClientTests` check the Warning line (URL, error kind, inner message, no key); full suite passes.

### S76 Radarr movie file quality and size
- **Spec:** LIB-16
- **Build:** the Radarr gallery tile's sub-line adds quality and size for downloaded movies.
- **Done when:** UI build passes; the tiles checked in the browser.

### S77 Sonarr interactive search
- **Spec:** LIB-17
- **Build:** release list and grab endpoints in `LibraryEndpoints`, `ArrClient.Post`; a release modal on `SonarrSeason.svelte`; `Modal` gets a `wide` option.
- **Done when:** `LibraryTests` cover listing, grabbing, the missing guid and the expired release; UI build passes; the modal checked in the browser.

### S78 Season count on show posters
- **Spec:** LIB-18
- **Build:** a `corner` label on `PosterTile`, set by the Sonarr gallery.
- **Done when:** UI build passes; the posters checked in the browser.

### S79 Radarr interactive search
- **Spec:** LIB-19
- **Build:** a movie releases endpoint; the grab accepts Radarr; the release modal moves from `SonarrSeason.svelte` into `ReleasePicker.svelte`, used by both pages.
- **Done when:** `LibraryTests` cover the movie list and grab and refuse Lidarr; UI build passes; the movie modal checked in the browser.

### S80 Sortable release list
- **Spec:** LIB-20
- **Build:** sortable headings in `ReleasePicker.svelte` (the `ArrUpgrades` pattern); `quality_weight` on `ArrRelease`.
- **Done when:** `LibraryTests` check `quality_weight`; UI build passes; each column's sort checked in the browser.

### S81 Lidarr interactive search
- **Spec:** LIB-21
- **Build:** an album releases endpoint; the grab accepts Lidarr; `ReleasePicker` on `LidarrAlbum.svelte`.
- **Done when:** `LibraryTests` cover the album list and grab on `/api/v1`; UI build passes; the album modal checked in the browser.

### S82 Sonarr release calendar
- **Spec:** LIB-22
- **Build:** a calendar endpoint over Sonarr's `calendar`; `SonarrCalendar.svelte` (month grid, agenda on narrow screens) at `/sonarr/<id>/calendar`, linked from the shows gallery; `episodeState` moved to `lib/library.ts` for the season page and calendar.
- **Done when:** `LibraryTests` cover the range, show titles, order and the 400s; UI build passes; month grid, paging, links, the unmonitored toggle and the mobile agenda checked in the browser.

### S83 Radarr release calendar
- **Spec:** LIB-23
- **Build:** the calendar endpoint serves Radarr; the grid moves to `components/ReleaseCalendar.svelte` (entries built by each page), used by `SonarrCalendar.svelte` and the new `RadarrCalendar.svelte`, linked from the movies gallery.
- **Done when:** `LibraryTests` cover the Radarr calendar; UI build passes; both calendars checked in the browser.

### S84 Lidarr release calendar
- **Spec:** LIB-24
- **Build:** the calendar endpoint serves Lidarr (v1, `includeArtist`); `LidarrCalendar.svelte` on `ReleaseCalendar`, linked from the artists gallery; `dateOf` moved to `lib/library.ts`; an amber edge for partial albums.
- **Done when:** `LibraryTests` cover the Lidarr calendar on `/api/v1`; UI build passes; the calendar, its colours and album links checked in the browser.

### S85 Calendar link on every library page
- **Spec:** LIB-25
- **Build:** `LibraryHead` shows the calendar icon beside the breadcrumbs (its first crumb is the gallery); the galleries show theirs outside the loaded-only tools.
- **Done when:** UI build passes; the link checked on every library page of each app in the browser.

### S86 Global search
- **Spec:** LIB-26
- **Build:** `Arr/SearchEndpoints.cs`: a singleton `SearchIndex` (per-instance library snapshot, 10 min; failures 1 min) and `GET /api/search`; `components/GlobalSearch.svelte` in `Layout`, opened with Ctrl+Space.
- **Done when:** `SearchTests` cover matching, ranking, the cap of 10, links and paths, and a failing instance; UI build passes; the dialog, keyboard use and navigation checked in the browser.

### S87 Automatic and manual search on Upgrades rows
- **Spec:** UPG-03
- **Build:** `ArrUpgrades.svelte` reuses the library search endpoints and `ReleasePicker`; no API change.
- **Done when:** UI build passes; both searches and a grab checked in the browser against a stand-in Radarr.

### S88 SABnzbd categories tab
- **Spec:** SAB-11
- **Build:** `SabnzbdClient` reads, saves and deletes categories through `get_config`/`set_config`/`del_config`; three `category-settings` endpoints; `SabnzbdCategories.svelte` as a third tab of the Home SABnzbd card.
- **Done when:** `SabnzbdTests` cover listing, the calls sent, validation and a locked config; UI build passes; add, edit, remove and the Default category checked in the browser against a stand-in SABnzbd.

### S89 Delete a Sonarr show with its files
- **Spec:** LIB-27
- **Build:** `DELETE /api/instances/{id}/series/{seriesId}` in `LibraryEndpoints`; a Delete button and confirmation `Modal` on `SonarrShow.svelte`.
- **Done when:** `LibraryTests` cover the call sent and the Sonarr-only check; UI build passes; cancel and confirm checked in the browser against a stand-in Sonarr.

### S90 Delete a Radarr movie with its files
- **Spec:** LIB-28
- **Build:** `DELETE /api/instances/{id}/movies/{movieId}` in `LibraryEndpoints`; a Delete button and confirmation `Modal` on `RadarrMovie.svelte`.
- **Done when:** `LibraryTests` cover the call sent and the Radarr-only check; UI build passes; cancel and confirm checked in the browser against a stand-in Radarr.

### S91 Radarr Discover tab
- **Spec:** DISC-01, DISC-02, DISC-03
- **Build:** `GET /api/instances/{id}/discover` and `POST …/discover/{tmdbId}/add|ignore` in `LibraryEndpoints`; `RadarrDiscover.svelte` as a Radarr-only Discover tab on the Home card.
- **Done when:** `DiscoverTests` cover the list filter, the add body (profile, folder, fallback, refusals) and the exclusion body; UI build passes; add and ignore checked in the browser against a stand-in Radarr.

### S92 SABnzbd queue: labels and delete
- **Spec:** SAB-12
- **Build:** `Labels` on `SabnzbdItem`, `SabnzbdClient.DeleteQueueItem` and `DELETE /api/sabnzbd/instances/{id}/queue/{itemId}`; label badges, a Delete button and confirmation `Modal` in `SabnzbdQueue.svelte`.
- **Done when:** `SabnzbdTests` cover the labels, the delete call and a refusal; UI build passes; badges, cancel and confirm checked in the browser against a stand-in SABnzbd.

### S93 Indexer categories in the Prowlarr search
- **Spec:** PSRCH-07
- **Build:** `/api/prowlarr/categories` also reads `indexer` and appends the enabled usenet indexers' custom categories (ids 100000+), one per id.
- **Done when:** `ProwlarrTests` cover the merged list (shared id, disabled and torrent indexers left out); full suite passes.

### S94 Category column in Prowlarr search results
- **Spec:** PSRCH-08
- **Build:** `Category` on `SearchResult` (`ReleaseCategory` picks from the release's `categories`); a sortable Category column in `ProwlarrSearch.svelte`.
- **Done when:** `ProwlarrTests` cover the pick order; UI build passes; the column checked in the browser against a stand-in Prowlarr.

### S95 Search again in a result's category
- **Spec:** PSRCH-09
- **Build:** `CategoryId` on `SearchResult`; the Category cell in `ProwlarrSearch.svelte` becomes a link that sets the filter and calls `run()`.
- **Done when:** `ProwlarrTests` cover `category_id`; UI build passes; the click checked in the browser against a stand-in Prowlarr (filter set, search re-run with the category).

### S96 Delete a sent entry; compact search history buttons
- **Spec:** PSRCH-10
- **Build:** `Id` on `SentRelease` and `DELETE /api/prowlarr/sent/{id}`; a delete button per row in `ProwlarrSent.svelte`; smaller row buttons in the History tab of `ProwlarrSearch.svelte`.
- **Done when:** `ProwlarrTests` cover the delete (record gone, title no longer flagged, 404 after); UI build passes; both checked in the browser.

### S97 Uniform bare-icon row buttons
- **Spec:** UI-14
- **Build:** one `:is(td, [role='tabpanel']) .icon-btn` rule set in `app.css` (with the touch-size override); the per-component size overrides in `ArrWanted`, `RadarrDiscover`, `ProwlarrSearch` and `ProwlarrSent` removed, and the SABnzbd-only table rule folded in.
- **Done when:** UI build passes; every row button on Home measures the same size with no background or border (desktop and mobile), checked in the browser.

### S98 Spinner on search buttons
- **Spec:** UI-15
- **Build:** a `busy` prop on `IconButton` (spinner instead of the icon, disabled, `aria-busy`); set from per-item in-flight state in `ArrWanted`, `RadarrMovie`, `LidarrAlbum`, `SonarrSeason` and the Home card's Run now.
- **Done when:** UI build passes; a search button shows the spinner and is disabled while its request runs and returns to its icon afterwards, checked in the browser.

### S99 Search count on the Missing tab
- **Spec:** MISS-03
- **Build:** `UpgradeItem.Searches`, filled on the missing list from `SearchedEntities` (episode, movie or album keys); a sortable Searches column in `ArrWanted` when items carry it.
- **Done when:** a test shows the count on a missing item (0 for one never searched); UI build passes; the column shows and sorts, checked in the browser.

---

## Notes

Decisions and findings made during implementation (newest first). If one changes behaviour, also update SPEC.md §19.

- **DB-15:** MySql.Data 26.10.0 checks its time limit only after an async read, and then throws away the bytes it read: the connection is out of step but goes back to the pool, and that query or the next one on it waits forever, or takes a garbage length and gigabytes. `SqlFixes.Limit` stops the query on the server first. Look again when the connector is updated.
- **SUBS-13:** each kind of job (`EncodeJob.Removals`) has its own lanes. A file is still changed by one job at a time, so a removal lane that finishes wakes the others.
- **AUTH-17:** what a key opens is `ApiKeys.Reads` and `Controls`; a new endpoint is closed to keys until it is added there. The check sits in `ClientAndBypass`, before authorization, because endpoints with `AllowAnonymous` never reach the policy.
- **SYS-01:** the encoder's share counts processes by name (`SystemLoad.EncoderNames`): a job that runs a new tool needs its name there.
- **API-01:** `UseStatusCodePages` gives words to answers without a body, so an endpoint may still return a bare `Results.NotFound()`. `UseExceptionHandler` sits outside `DatabaseDown`, which keeps its own 503, and is off in development; a test that needs it sets `environment` to `Production`.
- **Local tests:** with a fake clock, `TestApp` gives the app a `SkipsMissedTicks`: `FakeTimeProvider` fires every tick an `Advance` passes, and a day is 86,400 for each one-second timer. The test project uses the server GC, without which the run takes twice as long. The UI tests turn off Node 25's own `localStorage`.
- **MariaDB:** the `general_settings` row is nearly at the 65,535 bytes a row may have (each `varchar(n)` counts 4n). A new text setting there gets no length, so it is a `longtext`; only the MariaDB tests show it.
- **CAST-14:** a Chromecast says which app runs on it, not what the TV shows from another input, so a rule is the only sure way. It is checked where a request starts something, not in `Caster`: what goes on by itself
  must not stop when the hours begin. `busy` in a 409 means that it can be insisted on; without it, it can't.
- **CAST-15:** a cast changes hands when another account’s title has its turn, so place, history and screen time need no second kind of owner. `Save` takes the video and whose it is in one go, so a place never lands with the next one's account.
  A title leaves the line only once it plays or can't: two presses of Next at once would lose one otherwise. Order changes are steps, not a whole list, as someone may add meanwhile, or not see all of it.
- **USERS-40:** what was given is on the day's row of `screen_days`, so it ends with the day by itself. Bedtime needs a moment as well (`open_until`), which is read from any day's row, as it can be past midnight.
- **MEDIA-82:** the room is made by the server, not by a player as with WATCH-45: the title was in everybody's choice, so everybody may see it (USERS-36). One room under the pick's lock, however many press it.
- **MEDIA-83:** no kind of message of its own (NOTIFY-21): it is somebody here asking you to watch something, as a recommendation is. Undelivered in quiet hours, it stays on the list in the app.
- **USERS-41:** a phone shows two buttons at most, so 60 minutes are left to the page. The service worker answers for both kinds of message in one function (REQ-27).
- **USERS-42:** the nights around now are worked out as moments (`ScreenTime.Night`), as a bedtime can cross midnight and another weekday's rule. Time left looks only one day ahead for a bedtime: "3 days left" helps nobody.
- **USERS-43:** the library is read as the admin and only the history as the child, so titles from before an age limit show too.
- **USERS-44:** the server keeps names (`teal`, `fox`), and `lib/looks.ts` what they look like. No pictures of one's own: that takes uploads, resizing and a place to keep them.
- **PLAY-48:** measured in Chromium with two generated tones: the next song was heard 80 ms after the end when started at `ended`, though the file was loaded. Recorded through Web Audio it looks like 10 ms: the rest is the way to the sound card, so only `currentTime` against the clock shows it. Learning the time brought it to within 10 ms. Exact would be Web Audio with whole songs in memory, which a locked phone stops.
- **MEDIA-94:** the server fills the list, not the browser, as Play and a TV ask it what comes next. The title just watched is kept in while looking for the one after it. No filters for picture, codec and languages: those come from other, slower reads.
- **MEDIA-93:** off by default: an account gave its thumbs before others could see them.
- **MEDIA-96:** known by the word "watchlist" in the file's name, as Trakt's other lists have rows of the same shape.
- **UI languages:** offered and put off by the owner ("None for now"): about 2,200 texts in the UI and 470 in the server.
- **PLAY-49:** the devices speak through the server every 4 seconds, as the page has no line open to it. What is handed over is the browser's own business: the server only passes it on, within the account.
- **PLAY-50:** a browser can't give an `<audio>`'s sound back once Web Audio has it, so it is taken only when something is set, and stays taken until the song's element goes. Some phones may stop such music when they are locked; not tried on one.
- **WATCH-67:** in the browser, not the server: it is the browser that says what was played. Only a Chromecast is followed by the server, which is told.
- **MEDIA-99:** the room is made when the first one starts it, and which it is stays in memory: rooms don't outlive a restart either.
- **USERS-45:** no preferences and messages in the file: those are of this RnHuntarr.
- **AUTH-15:** wrong PINs are counted in memory by session, before looking at them, so that many at once are not all the first. A restart forgets the count; five more tries are no help with 10,000 PINs.
- **PLAY-51:** the queue lives in the host's browser, so that asks for the songs. An answer that got lost is given again, as the page says which song it had last.
- **MEDIA-100:** picked at random each time, without a memory of what came before, but never the same title twice in a row. Keep one if people find that shows come by unevenly.
- **CAST-17:** a time that doesn't exist on the day summer time starts is skipped that day. `Caster.Start(quiet:)` also ends nothing else of the account, as nobody is there to have meant that.
- **MEDIA-90:** neither service documents its export, so Trakt's files are read by their shape (anything with a time it was watched) and Letterboxd's by the names of the columns. The file is sent twice, to look and to save, so the server keeps nothing in between. It merges as Plex's plays do (`Rewatch.Merge`).
- **MEDIA-91:** the ids are in one column as `,2,5,`, asked with `LIKE`: a list has a few, and no other table has to follow when it is deleted. Chosen people of whom none is left must never turn into everyone, so that is refused.
- **PLAY-47:** a room of its own beside WATCH-45's: there everybody waits for whoever loads, which would stop the music for each phone. The queue has a version of its own, so all players telling at once that the song ended move it on once.
- **WATCH-65:** only of what plays, as opening it checked the age limit and found its name.
- **UI-84:** the root's font size, as sizes are in `rem`. `theme.js` sets it before the first paint.
- **AUTH-12:** the TV polls with a key, not with the code: whoever reads the code off the screen can only let the TV in, not sign in themselves. What is approved holds the security stamp, so a password change in between ends it.
- **REQ-30:** one column (`waits_since`) says from when to count and, once null, that they were told. An app that can't be asked is tried again an hour later rather than taken for "nothing looks for it".
- **WATCH-64:** a second `<track>`: the browser keeps lines of two showing tracks apart. `<c.second>` around each line gives it a colour through `::cue()`.
- **AUTH-13:** a row in `invitations` with `reset_for`: the same token, expiry and "its maker is still an admin". The two kinds are looked up apart, so neither link opens the other's page.
- **AUTH-14:** a cookie of the browser rather than comparing device names: two of the same phone have one name, and a browser's changes with its version. A cleared browser counts as new. So does every browser once, at its next sign-in after this release.
- **NOTIFY-26:** `list_news` holds what was added until it is told; the rows go first, so a crash in between loses a message rather than repeating it.
- **CAL-05:** the key is on the account's row, readable, as the admins' is in the settings (CAL-01): the page has to show the link again. It opens only a calendar.
- **MEDIA-87:** the message's address ends in `?watched={item}`; the page and the message read what to mark from it (`lib/watchedTogether.ts`), and the usual watched endpoint does it, so only the account itself marks.
- **PLAY-46:** the timer ticks instead of one long `setTimeout`, and works with the time of day, so a tab that slept doesn't play on.
- **MEDIA-81:** the next episode is put in the same `<video>`: another element would leave full screen and wait for a tap on an iPhone. A season's last episode can't be told on the device, so the next season waits for a press.
- **UPD-03:** the server doesn't know what an account was told; `rn-huntarr.news-seen` does (UI-24). Without that key the account's date (`created_at` in `GET /api/auth/mode`) against the release's tells what is new to it; saved choices can't, as every page load saves some.
- **WATCH-61:** the timing's key is the file's size, date and stream, not the *arr's file id: that stays when RnHuntarr encodes the file, though the streams may change places.
- **CAST-10..13:** opening a video (`WatchEndpoints.Open`) no longer needs a request: `Auth.For` stands for the account, so age limits, screen time and lists hold when nobody is there. A page only names the
  stream it opened; title, languages and next episode are the server's own. "Still watching?" loads the next one paused, so the TV's own remote can answer it. A new stream is loaded before the old one ends, as the TV
  still plays that. The list is asked every 20 seconds while nothing plays, or nobody would see what another started.
- **MEDIA-78:** the lines are in a SQLite file of their own (FTS5), also with MariaDB: a library's dialogue is far bigger than the rest of the data and would be in every backup. Rows hold three lines and overlap by one, so a
  sentence cut in two is found. A full-text table's `RETURNING rowid` isn't the row's number: they are numbered by hand. Words in scripts without spaces (Chinese, Japanese, Thai) are only found as whole pieces.
- **CAST-08, 09:** multicast doesn't leave Docker's network, but ordinary connections do, so the search tries port 8009 on each address (256 at a time, 2 seconds each: a sleeping TV is slow to answer). A container can't tell which network is the home's; the browser's address, the *arrs' and saved devices do. A proxy in front hides the browser's, unless it sends `X-Forwarded-For`. Networks are taken as 512 long, as some homes have `/23`.
- **CAST:** WATCH-58 and PLAY-45 first used the browser's Remote Playback API, tried without a device. With one, Chrome and Edge on a computer refuse HLS, what hls.js plays and all audio, at once, as "The prompt was dismissed", which was taken for a closed list, so nothing happened at all. One MP4 made while it plays did cast, but after a seek on the TV Chrome let go, even for an ordinary file. The server steering the TV does all of it. A Cast device's certificate is its own, so it isn't checked; the TV only gets addresses of one stream or song each. The app that runs is known by its session, and what it plays by its address: a status can still be about the song before.
- **PLAY-45:** with AirPlay, a TV or speaker belongs to one media element, and the player has one for each song, so while it is on a single one plays the queue. Its next address is asked for ahead, as a song that ends has no click to wait with. Not tried with a real device. For a Chromecast the player gets a stand-in for its audio element (`FarAudio`), so its controls work as they are.
- **MEDIA-76:** a video that couldn't be made isn't asked for again every few minutes: it stays under Downloads as failed, and removing it there tries again. What is kept is told apart from what was saved by hand by the show that brought it.
- **MEDIA-77:** polled, not a stream of events: a phone whose screen goes dark drops a stream at once, and the others would then agree without that person.
- **WATCH-60:** the ends of episodes that were compared for their intro already are read once, as their row says nothing was tried for credits yet.
- **WATCH-58:** Chromecasts: see CAST above. A TV shows none of the page's own subtitle tracks, so text ones are drawn in by ffmpeg's `subtitles` filter; `setpts` puts the film's clock right for it, as ffmpeg counts from where it starts. The image's font has Latin, Greek, Cyrillic, Arabic and Hebrew, not Chinese, Japanese, Korean or Thai.
- **QUEUE-27:** matching is by names only: another player's paths are its own, and a path from here has the names in it as well. A name can hold " - ", so each place to split is tried and the library decides which is right.
- **NOTIFY-24:** a tap on a notification doesn't say which message it was, and Safari's service worker can't read the CSRF cookie to mark it. So the page marks what is about it, which also covers walking there. A message read on another device leaves the number on this one until it opens or gets the next message: browsers demand a visible notification for each push.
- **MEDIA-75:** a cache keeps only whole answers, and reading a part of one reads all of it, so a video is cached in 8 MB parts. `sw.js` ends each answer with its part, whatever range was asked for, and the browser asks on; one long stream would end when the browser stops the service worker. Of the browsers only Safari shows an MP4's own subtitles, so the others get WebVTT. The simple player is one of its own: that of WATCH-01 needs a session on the server.
- **MEDIA-74:** the jobs are rows in `phone_videos`, so a restart loses none; the file's name is a hash of the original (path, size, time), the size and the sound track, so a replaced original is made anew. ffmpeg marks an MP4's first subtitle as on whatever `-disposition` says, and players then show it, so `SubtitlesOff` clears that bit in the finished file. A try that fails in its first 5% is repeated on the processor, then without subtitles. The cap counts what is waiting at the most it can take. The routes name the original's file so that the age gate covers them.
- **USERS-39:** an invitation makes only users: whoever gets hold of the link gets in, so an admin is made on the Users page. The row is deleted in the same transaction that adds the account, which is what makes it work once; a name taken at that moment puts it back. An invitation has the `user_id` of the admin who made it, so removing that account (USERS-15) removes it too.
- **MEDIA-73, WATCH-57, WATCH-05:** the buttons behind More stay built while its popover is closed (`display: contents`, its buttons hidden), as a dialog inside something with `display: none` doesn't show. The lower size is one below the largest offered while none is chosen: that is what a video is converted to.
- **WATCH-56:** `watch_progress` keeps meaning "the last time", so everything that reads it (watched marks, Plex, cleanup, suggestions) is unchanged; only History and Your viewing add `past_viewings`. A row that is watched with position 0 is a finished viewing; a new one starts at 0.1 s so the two differ. Undo puts a place back at its old moment, which also removes the entry kept for it.
- **PLAY-43:** a whole file is made before anything is sent: an MP4 needs its index in front, and iPhones only play audio that answers ranges. The copy's last access time says when it was played, not its write time: that is the ETag, and changing it between two ranges would start the song again.
- **REQ-28:** Sonarr answers an IMDb number of a movie with an error or nothing, so an error there counts as nothing found. Tried with made-up answers, not with a real Sonarr or Radarr.
- **PLAY-42:** `sw.js` answers only addresses with `?saved`, so nothing else goes through it, and slices the cached file itself: `<audio>` asks for ranges and the Cache API keeps whole files only. The app's own files are kept from the first saved song on (list: `offline.json`, written by the build), and read from the cache only when the server doesn't answer. Tried on localhost by stopping the server; not on a phone.
- **PLAY-41:** the next song becomes the current one when the overlap starts, and the old `<audio>` stays in the page until it is over. The elements must keep their order there: one that is moved stops.
- **UI-82:** listens in the capture phase, as both players use the arrow keys. Tried with a keyboard, not on a TV.
- **USERS-38:** time is counted from the player's progress reports, never more than has passed since the last one, so seeking costs nothing.
- **REQ-27:** the service worker reads the CSRF token from `cookieStore`; Firefox and Safari without it open the page.
- **MEDIA-63..66, REQ-24..26, PROB-08, NOTIFY-20..22, PLAY-40, QUEUE-25, 26:** a movie waited for is a row in `followed_shows` like a followed show; the instance says which it is, and it goes once told. Messages held back in quiet hours are deleted before they are sent, one round at a time, so none comes twice. Loudness is measured when a player asks, not in a background job: reading a whole library through ffmpeg would take days of disk use for songs nobody plays. A page takes the queue over only when it has nothing unsaved of its own, so going out of view sends that first.
- **PLEX-09:** the artwork is put over the lists where they are read (`AllSeries`, `AllMovies`, `OneSeries`), so every page and the search use it without knowing. A picture that fails redirects to the *arr's own cover address.
- **PLEX-07:** `watch_progress.plex_at` holds the `updated_at` that Plex knows, so a row is a play to send when the two differ: the player and the watched marks needn't know about Plex. Plex's calls (`/:/scrobble`, `/:/progress`) take no date and answer nothing, so the item is read again for the time it got.
- **PLEX-03:** Plex's `/status/sessions/history/all` lists what was started, not what was finished, so each account's own library listing is read instead, with the per-account server token from plex.tv's `shared_servers` (XML, undocumented; Tautulli and python-plexapi use it too). Sorted by `lastViewedAt:desc`, so a sync stops at the first page with nothing new. Tested against a fake server only.
- **Test speed:** `dotnet test` went from about 36 s to 21–29 s on a 16-thread laptop. Classes run side by side but their tests one by one, so the largest and slowest start first (`LargestFirst`; name a class that waits a lot in `Long`). In a `TestApp` on real time a wait of exactly 1 s takes 10 ms (`ShortSecond`), and apps share one data-protection key unless `MakesOwnKey`. Startup no longer calls `Migrate()` when nothing is pending: it took a database lock and compared the model each time, which `MariaDbTests` checks anyway. Tried without effect: no SQLite disk sync, 8 instead of 16 test threads.
- **MEDIA-22:** Home's Recently aired shows reads Sonarr's calendar (the last 14 days up to the end of today, UTC) under the calendar's own cache prefix, so the existing invalidation covers it. Sonarr's `previousAiring` on a show would save the call, but doesn't say whether that episode was downloaded.
- **LYR-01:** `dotnet ef migrations add … --context HuntarrDb` scaffolds a *MariaDB* migration: EF finds `MariaDbDesignFactory` for `HuntarrDb` too (the factory interface is covariant). Take the interface off the class while adding the SQLite migration, then put it back.
- **S86:** Sonarr and Lidarr list episodes and tracks only per show / artist, so each search can't ask the *arrs live; a whole-library snapshot per instance is kept for 10 minutes instead (edits in the *arr show up late). Seasons get no results of their own: an episode's context carries `SxxEyy` and the show. Checked in the browser against stand-ins serving the Sonarr/Radarr fixtures and inline Lidarr data; an unreachable instance first made every keystroke wait ~2 s, hence the 1-minute failure cache and the 5 s cap.
- **S77:** The grab sends only guid and indexer id: Sonarr finds the release in its search cache by those, as its own UI does. A release Sonarr can't map to the episode (its UI's "override" flow) is out of scope; Sonarr's error comes back as a 502 with its summary. Only Sonarr for now. Found on the way: tooltips inside a modal were drawn under it (Bootstrap put them on `<body>`, below the dialog's top layer); `tip` now puts them in the dialog.
- **S75:** Added after a "Could not connect." seen twice against the stand-ins and never reproduced: that summary hid which of several transport failures it was. Logged once, in `ArrClient.Send`, so every caller (pages, engine, stats) gets it. An *arr that's down logs a Warning per failed request; the engine and stats already log a line per failure, so it roughly doubles those lines rather than adding new noise. SABnzbd's client is left alone: its API key is in the URL.
- **S73:** The files come from `episodefile?seriesId=` (one more request, both fetched together) rather than `episode?includeEpisodeFile=true`, which older Sonarr v3 builds don't support. Quality and size sit in one column to keep the table compact.
- **S72:** An album has a file per track, so delete removes them one `DELETE trackfile/{id}` at a time rather than with Lidarr's bulk endpoint, which needs a request body our client's `Delete` doesn't send; albums are tens of files, so the extra requests don't matter. If one fails part-way, the error shows and the rest stay; the reload shows what's left.
- **S71:** Mirrors S70; the monitored toggle was already on the movie page (S67), so only search and delete were added.
- **S70:** "Delete episode" deletes the episode's file: Sonarr has no way to delete an episode itself (it comes from the metadata). The file id is looked up server-side so the browser can't name another file. Manual searches are left out of the cap and History because the user asked for them, like a search started in Sonarr's own UI.
- **S69:** Browser-only, no API change: the lists already carry `monitored`. One shared setting rather than one per page, since someone who hides unmonitored items wants them hidden everywhere; kept in localStorage like the theme (UI-13).
- **S68:** Links use the same *arr paths as History (HIST-07), plus Lidarr's `album/<foreignAlbumId>`. A season links to its show, since Sonarr has no season page. The instance URL is the one RnHuntarr talks to; if that's an internal address the link only works where it resolves, same as the Home card's open button.
- **S67:** The toggles send the item back as the *arr returned it (as JSON, not our trimmed records) so no field is lost; that is how the *arrs' own UIs save it too. Toggling a show or artist doesn't cascade to seasons or albums, matching the *arrs. Movies and albums keep their status badge beside the checkbox; on shows and artists the checkbox replaces the Unmonitored badge.
- **S66 fix:** Reported against a real Sonarr: covers came back 502 "Redirected (302)", because the `/MediaCover` web path is behind the *arr's login page and only accepts a session, not the API key. The proxy now reads the API's `mediacover` route instead (Sonarr/Radarr `mediacover/{id}/{file}`, Lidarr `mediacover/artist|album/{id}/{file}`), which takes the key. Tests now answer the web path with a 302 so a regression fails.
- **S66:** Covers go through RnHuntarr because the CSP is `img-src 'self'` and `MediaCover` needs the API key; the path is pinned to the shape the *arrs use so the proxy can't be pointed at the API. The 500 px copies are what the *arrs make for their own UI; the original is the fallback (and a tile with no image shows its title instead). Seasons without their own poster use the show's. Checked in the browser against stand-ins serving generated PNGs (one album with no 500 px copy, to exercise the fallback). Not checked against real *arrs.
- **S65:** Same shape as S63 one level shallower: artists expand to albums (no track list). Album status: downloaded (every track on disk), partial (some), unmonitored, unreleased, else missing. No Lidarr artist/album fixtures were recorded, so the test uses inline JSON in Lidarr 2.x's shape. Checked in the browser against the stand-ins.
- **S64:** Same shape as S63 but a flat table, since movies have no seasons. Status: downloaded, unmonitored, unreleased (Radarr's `isAvailable` false), else missing. Checked in the browser against the stand-ins serving the Radarr fixture.
- **S63:** Read-only and Sonarr only, as asked. The series list comes whole and is filtered in the browser; episodes load when a show is first opened. Episode status: downloaded, unmonitored, unaired (future or no air date), else missing. Checked in the browser against the stand-ins serving the Sonarr fixtures.
- **S62:** The count is SABnzbd's whole history total (`noofslots`), read as page 1 of the existing history endpoint, so no new API. It is polled with the stats once a minute rather than with the 3-second queue, since history changes only when a download finishes. Checked in the browser against the stand-ins: the pill shows 12, and deleting an entry drops it to 11 at once. README screenshots retaken afterwards (light mode): Home shows the History pill; Sonarr only changed in its times; History is unchanged. Retaken again after the sidebar version moved beside the GitHub link (all three shots).

- **S61:** The theme is a per-browser choice, not a server setting, so it needs no API and works on the login page too. Dark stays the default rather than following the OS, as UI-05 asks; the theme is set from `main.ts` (the CSP blocks an inline script), so a light-mode page may flash dark for a moment while loading. Checked in the browser against the stand-ins: Home, an app settings page and Logs in light, then back to dark. README screenshots retaken afterwards in light mode (same sizes; the headless Chrome profile had `rn-huntarr.theme=light` set in its localStorage first, through a throw-away page in `wwwroot`).

- **S60:** Home cards show only the primary, so the header counters and Reset counters are now that instance's, not the app's; "Reset all counters" still resets everything. History stays app-wide (each row names its instance); Upgrades and Logs follow the primary. Hunting is unchanged: every enabled instance still hunts, only Home hides the others. The "trigger" button moved to the header is the import button (IMPORT-02). The bar size difference was the fill covering the track's inset-shadow outline, so a filled part looked 2 px taller than the empty track; a real border fixes it. S58's "no row hover inside cards" is reversed at the user's request; rows use the full hover colour so they still show on the tinted card. Checked in the browser against the stand-ins. README screenshots retaken afterwards: Home is now 1400x1200 (one instance per card, actions in the header, darker footers); the Sonarr settings shot shows the Primary badge and the ★ tab; History is unchanged.

- **S59:** The list is the upgrade hunt's own candidate pool (same query and filters, recency ignored), so it is what gets upgraded "at some point". The whole list is returned and searched, sorted and paged in the browser (one *arr read per tab open or instance switch); revisit if a library has tens of thousands of cutoff-unmet items. The requested "Upgrade" count reuses the STAT-05 cutoff-unmet count, relabelled "Upgrades": it is the same `wanted/cutoff` monitored total, so a second number would only repeat it (Sonarr's list can be a few lower, since undated episodes are left out). The *arr wanted lists return monitored items only even without `monitored=true` (S09 finding), so unmonitoring always takes an item out of the hunt. Checked in the browser against the stand-ins (which now serve cutoff lists and accept the unmonitor PUTs); not tried against a real *arr. README screenshots retaken afterwards: Home shows the Upgrades tab on each app card (still on Overview) and the "Upgrades" count; Sonarr only changed in its times; History is unchanged. No shot of an open Upgrades tab.

- **S58:** The "sub-portion" was the instance row's own hover background (from S38), which lit one row inside the card while the card's S51 border and shadow were hard to see. Now only the card changes: a light background tint plus the S51 border and shadow; rows and tables inside Home cards have no hover of their own (tables on other pages keep theirs). The delete removes the history entry only, not files: SABnzbd's `del_files` (failed jobs only) isn't offered. Checked in the browser against the stand-in SABnzbd, which now handles deletes; not tried against a real SABnzbd. README screenshots retaken afterwards (8429b49), but neither change shows in a still shot (hover needs a pointer; the delete button is on the SABnzbd History tab, not the default Queue tab), so only the times in Home and Sonarr changed.
- **S57:** Polled (every 5 s, `after` the last id) rather than streamed: the *arr REST API has no log stream endpoint. Only the newest 100 entries are read per poll, so a burst of more than 100 lines within 5 s leaves a gap. Entries come from the *arr's log database, which holds INFO and above unless its log level is raised. Checked in the browser against the stand-ins (which now serve a log that grows every 4 s); not tried against a real *arr. Switching instance first carried over the old instance's last id; the reload now hangs off an `$effect` on the chosen instance. README screenshots retaken afterwards (6c79c67): Home shows the Logs tab on each app card, still on Overview; no shot of an open log.
- **S56:** Radarr uses `DownloadedMoviesScan` and Lidarr `DownloadedAlbumsScan`, the same commands their own "drone factory" style folder import uses; both take `path`. Checked against the stand-ins: the import endpoint returned 200 for Sonarr, Radarr and Lidarr. Not tried against a real Radarr or Lidarr. The S55 Sonarr-only check is gone; Readarr is now the only app that rejects an import folder. README screenshots retaken: Sonarr, Radarr and Lidarr in the shots config have import folders, so Home shows the button and the Sonarr settings shot shows the field.
- **S55:** Uses Sonarr's `DownloadedEpisodesScan` command, which imports a folder the same way Sonarr does for completed downloads (its "manual import" screen is interactive, so not usable here). Sonarr's default import mode applies (move for files not from a download client). The button only starts the command and doesn't wait; check Sonarr's activity for the outcome. Checked in the browser against the stand-in Sonarr (it had to start reading request bodies, as .NET sends JSON chunked). Not tried against a real Sonarr; README screenshots not retaken.
- **S54:** Missing is blue (the accent), upgrade purple, so neither reads as the old good/warn/bad fill. That drops the amber ≥80 % bar state; the count text turns red once the cap is reached instead, and the CAP-03 log warning at 80 % is unchanged. The old whole-bar native title (items this hour) is gone; items are in the segment tooltips. README screenshots retaken with an upgrade share seeded for this hour.
- **S53:** Asked for as "link upgrades too", but new upgrade rows already linked (now asserted in the upgrade tests): the plain upgrade rows were written before S52, and upgrades are rarer because upgrades per cycle defaults to 0. The backfill fixes every older row, missing and upgrade alike, using one or two list calls plus batched id lookups per instance; it runs even when the hunt is gated (cap, queue, daily limit), as it only reads. Not tried against a real *arr; Sonarr's `episodeIds` and Lidarr's `albumIds` query parameters are from their v3/v1 APIs. README screenshots retaken (history rows still use hand-set paths; the stand-ins don't serve the lookup endpoints).
- **S52:** The path is stored, not the full URL, so a changed instance URL still links; a deleted instance or one with no URL gives no link. Rows from before S52 stay plain text. Lidarr album entries link to the artist, as asked (Lidarr also has `/album/{foreignAlbumId}`). Radarr's `titleSlug` is the TMDb id from v4; on v3 it is a name slug, which v3 also routes. Not tried against a real *arr yet; the browser check used hand-set paths on the stand-ins. README screenshots retaken afterwards: the History shot gives every sample row a made-up path so the names show as links; Home keeps the 5 GB limit bar (1400x1396).
- **S51:** UI only. The bar is under the title so it shows on both the Queue and History tabs. It is the total across enabled SABnzbd instances, as the limit is, though Home shows only the first instance's card. When SABnzbd can't be read the bar is hidden; Settings says why. No lift on hover, as the cards are large. README screenshots retaken with a 5 GB limit so Home shows the bar; Home is now 1400x1396.
- **S50:** The limit is measured by SABnzbd, so it needs a SABnzbd instance; without one it does nothing. It stops searching only, not downloads already queued. The reached state lives in memory (a restart asks SABnzbd once more). `HuntStep` takes the limit as an optional constructor argument so the existing direct-construction tests didn't change. Checked in the browser against the stand-in SABnzbd (1.1 GB today): 5 GB showed "Downloaded today", 1 GB showed "Limit reached" and the next cycles of Sonarr, Sonarr 4K and Radarr reported the limit instead of searching. Not tried against a real SABnzbd. After S49/S50 the README screenshots were retaken; Home is now 1400x1357 (the SABnzbd card's tab strip).
- **S49:** The tab is on the Home card, not the Apps → SABnzbd page, which stays connection settings only (D-28). History is read live from SABnzbd, never stored, and only when the tab opens. `completed` is a Unix time and 0 while post-processing, shown as "—"; the total is the larger of `noofslots` and what the page reached. Page sizes reuse `HistoryEndpoints.ClampPageSize`. The card's narrow last column rule is scoped to the queue table (`.sab .queue`). Not tried against a real SABnzbd yet.
- **S48:** Identifiers keep "rn-huntarr": image and container names, URLs, `rn-huntarr.db` and log file names, the *arr user agent and the data-protection application name (changing it would invalidate the key ring and every session). Existing 2FA enrolments keep their old authenticator label. Minimal hosting fixes the web root when the builder is created, so `UseSetting("webroot")` in `WebApplicationFactory` was ignored and `UiHostingTests` read the built `wwwroot`; a clean clone with no UI build passes `dotnet test`. Deleting `wwwroot` after a build leaves a stale static web assets manifest that stops the host starting, even after `dotnet build`; that is a local build artifact, not a code fault. Home screenshot is now 1400x1310.
- **S47:** UI only. Cards with several instances keep per-row name, status and counts; only a single instance moves into the header. The SABnzbd card title stays a link (blue, underlined).
- **S46:** UI only.
- **S45:** UI only. The phone-width table font override was dropped (the base size is now smaller than it). Home screenshot is now 1400x1290 to fit the card tabs.
- **S44:** UI only. The double rule was the tab strip's bottom border plus the first instance row's top border. Page-level tabs keep the underline style; only `.app-card .tabs` changed.
- **S43:** UI only, no new endpoint (uses `GET /api/history?app=`). Unconfigured app cards keep their "Not configured" line without tabs.
- **S42:** UI only. A 0 % bar stays empty (the minimum width is dropped for `width: 0%`). Screenshots retaken the S41 way, with hourly_caps rows seeded so the meters show.
- **S41:** Docs only. Screenshots taken with headless Chrome (1400 px wide) against stand-in *arr/SABnzbd servers, made-up titles and no-login mode on a throwaway config; to retake them, seed the same way. The image publishing steps moved from the README to CONTRIBUTING.
- **S40:** UI only. 2FA was switched on and off in the browser with real TOTP codes. Opening a modal clears its fields and the last note.
- **S39:** Bootstrap Icons has no Docker logo, so Docker Hub uses `box-seam`.
- **S38:** UI only. Audit found inputs and selects at different heights, the textarea styled on one page only, unthemed checkboxes, no focus ring on selects/textareas, boxed fieldsets inside cards, three card-heading sizes, and per-page copies of form/label/checkbox rules. Settings sections are `fieldset.card`; the Scheduling Days legend is styled as a label (it captions a field, not a section).
- **S37:** UI only; the API is unchanged (`?app=`). Switching tabs goes back to page 1 and keeps the search text.
- **S36:** UI only. The app page picks its first tab after loading (an `$effect` alone picked App defaults before the instances arrived); the effect still covers a removed instance.
- **S35:** UI only. History retention moved next to System on the General tab (one field didn't warrant its own tab).
- **S34:** UI only. Add errors stay in the modal; success closes it and shows "Added: …" above the list. The server-time line is a snippet shown in both the Schedules tab and the modal.
- **S33:** Endpoint in `StatsEndpoints.cs`; the four reads per instance run in parallel, instances too. `.sab-stats` CSS renamed `.card-stats` and shared with the instance rows. Fixture `sonarr/calendar.json`; tests `StatsEndpointsTests` +3.
- **S32:** Queue and stats endpoints share `SabnzbdEndpoints.Read` (not found / disabled / not configured / error message). The card polls stats every 60 s. `bytes()` in `lib/sabnzbd.ts`. Fixture `sabnzbd/server_stats.json`; tests `SabnzbdTests` +2.
- **S31:** Swaparr removed at the user's request (D-29). Deleted `Engine/Swaparr.cs`, `Engine/SwaparrEndpoints.cs`, `pages/Swaparr.svelte`, `SwaparrTests`, `SwaparrApiTests`; `HuntStep` now only hunts. Migration `RemoveSwaparr` drops the three tables and the `swaparr_enabled` / `stats.swaparr_removed` columns. Old `swaparr` History rows are kept. The S24/S25 notes below are historical.
- **S30:** The Apps → SABnzbd cards polled the queue every 3 s, which reset them while editing; the queue now lives on Home for the primary instance only (D-28). New: `ui/src/components/SabnzbdQueue.svelte` (the queue part of the old card), migration `SabnzbdPrimary` (column plus making the first existing instance primary). Tests: `SabnzbdTests` +1.
- **S30 shortcuts:** non-primary instances have no queue view anywhere; add a picker or per-instance cards on Home if that's wanted.
- **S29:** SABnzbd was out of scope in §2.2 and was added at the user's request (SPEC §21, D-27). New code: `Data/SabnzbdInstance.cs` (plus `IHasApiKey`, so `SettingsEndpoints.Merge` keeps write-only keys for both kinds of instance), `Sabnzbd/SabnzbdClient.cs`, `Sabnzbd/SabnzbdEndpoints.cs`, migration `Sabnzbd`, `ui/src/pages/Sabnzbd.svelte`, `ui/src/components/SabnzbdCard.svelte`. `ArrErrors.Describe` now also takes an app name string. Tests: `SabnzbdTests` (16). Checked against a real SABnzbd 5.1.3 container (linuxserver image) with an NZB added: queue, pause/resume of one item and of the queue, wrong key, offline. That run found the 403 wrong-key reply and the `noofslots_total` quirk (D-27).
- **S29 shortcuts:** the queue shows the first 100 items (`SabnzbdClient.QueueLimit`); the fixture is hand-written in the 4.x/5.x shape. No Home dashboard card and no SABnzbd integration test in CI yet.

- **S28:** The checklist under the S28 slice above ticks off SEC-01..11 and DEF-01..15 with their tests. New in this slice:
  - `/api/openapi.json`;
  - `ArrIntegrationTests` plus the CI `integration` job;
  - `AuthTests.Sessions_survive_a_restart…` (`TestApp` gained `configDir`/`KeepConfigDir`);
  - `UiSourceTests` (SEC-06 guard);
  - workstation GC.
- **S28 risks:** the integration tests use `:latest` linuxserver images, so a new *arr release can break CI without a code change. That is intended (D-14: current stable); pin tags if it gets noisy. They cover empty libraries only: adding real series/movies needs the *arr metadata services online, so selection against real data stays covered by the recorded fixtures.

- **S27:** `ui/src/pages/Scheduling.svelte`: add form (hour/minute selects defaulting to the next full server hour, weekday checkboxes, action select with the SCHED-02 labels and API limits 5–100, target select with All / each configured app / each instance from `/api/status`), server clock and zone next to the pickers (SCHED-09), schedules table (time, days, action, target, last run, on/off toggle via partial PUT, Delete with confirm, UI-06), "Scheduled API limits in effect" with Clear, and the execution history. Home's cap line now reads "5 (scheduled) · configured 20" with a Clear button (SCHED-02).
- **S27 server clock:** the browser's own zone may differ from the server's, and the zone id may be a Windows name `Intl` rejects (S26 note). So the page takes the UTC offset from `server_time`, keeps its own skew, and shows the server's wall clock with the UTC getters; the zone id is shown as text only. Shortcut: the offset is fixed at page load, so a DST change while the page stays open shows the old offset until reload.
- **S27 verified** in the browser: added "API limit 5 · Wed · Radarr Dead" for the current server minute; it fired on the next check (history "success", Last run 2026-12-09, override list "5 (scheduled) · configured 20"); Home showed the same and its Clear put the limit back to 20; the on/off toggle saved; an invalid action showed one labelled error; Delete with confirm left the empty state. Two run entries from S26/S27 checks stay in the dev DB's history.

- **S26:** `Data/Schedule.cs` (`schedules`, `schedule_runs`; migration `Schedules`), `Engine/Scheduler.cs` (hosted service: a check at start-up and then every 60 s; public `Tick` for tests), `Engine/ScheduleEndpoints.cs` (CRUD, history, `DELETE /api/instances/{id}/cap-override`). Actions set `paused`/`cap_override` on the targeted live instances, never `enabled` (DEF-02) or `hourly_cap` (D-11), then publish SettingsChanged so loops reload. Rules in SPEC D-25.
- **S26 for S27:** `/api/system/info` reports the time zone as the OS id, which is a Windows name (e.g. "Alberta Standard Time") on a Windows dev box but the IANA name in the Docker image (TZ). The Scheduling page should show it as text and not feed it to `Intl`.
- **S26 tests:** a fake-clock table for the window edges (a second early, start, last second, end, later), once a day across a fresh scheduler (restart), weekdays, the midnight crossing, a +2 h zone; each action × target (global, app, instance) checking that `enabled` and `hourly_cap` stay, and that loops are notified; error/skipped runs; the 50-run limit; `api-N` parsing; API CRUD, field validation, partial PUT, time change re-arming, history, cap-override clear.
- **S26 verified** live: an `api-7` global entry for the current minute fired on the next check ("Hourly cap set to 7 on Radarr Dead.", in the system log and the history); `/api/hourly-caps` showed limit 7, configured 20. Entry deleted and override cleared afterwards.

- **S25:** `Engine/SwaparrEndpoints.cs` (status, reset; reset reuses `StatsEndpoints.ReadResetScope`); `swaparr_strikes.status` column (migration `SwaparrStatus`), refreshed on every run along with the name. `ui/src/pages/Swaparr.svelte`: Beta note, settings form (the two text thresholds are checked client-side with the server's patterns), Save/Reset with unsaved-changes tracking, per-instance card with opt-in toggle, counts, tracked-items table (names as text), "Reset strikes" per instance and "Reset all strikes", both confirmed (UI-06). Rules in SPEC D-24.
- **S25 found:** `structuredClone` throws on a `$state` proxy; take a copy of fetched data before assigning it to state (as Settings does via `take`).
- **S25 verified** in the browser with three strike rows seeded into the dev DB (one named `<img src=x onerror=…>`, shown as text): opt-in toggle saved, `2 hours` rejected with the format hint and Save disabled, `90m` saved, per-instance reset with confirm → "Reset (3 items forgotten)". Dev settings put back (2h, opt-in off).

- **S24:** `Engine/Swaparr.cs`: pure `Decide` (SWAP-05), `SwapLimits` (parses §5.3 with fallbacks), `FetchQueue`/`Normalise` (SWAP-01/02, paged and bare-list shapes), `RunAsync` (strikes, SWAP-04 clean-up, removal + blocklist, re-remove, dry run, history + stats). Tables `swaparr_strikes` (instance + queue id) and `swaparr_removed` (instance + hash of name/size), column `stats.swaparr_removed` (migration `Swaparr`). `ArrClient.Delete`. Wired at the end of `HuntStep.RunAsync` (the hunt part moved to `Hunt`), so it runs after cap/queue gates and never when paused (the loop stops earlier). Logs go to `swaparr.log` via a nested app scope (tested: the inner scope wins). Instance DELETE also clears its strikes and removed-items. Rules in SPEC D-23.
- **S24 for S25:** `GET /api/swaparr/status` can read `swaparr_strikes` (total_tracked = rows, currently_striked = rows with strikes > 0) and `stats.swaparr_removed`; reset = delete the instance's (or all) `swaparr_strikes` rows. Keep `swaparr_removed` on reset, so re-remove keeps working (decide in S25).
- **S24 risk (as specced):** a *completed* download that stays in the queue (e.g. import blocked) has ETA 0 and earns "No progress" strikes, so it's removed after `max_strikes` cycles. That's the SWAP-05 table as written; revisit if users hit it.
- **S24 verified:** a real Lidarr (linuxserver latest) answers `queue?page=1&pageSize=100&includeAlbum=true` with the paged shape; DELETE of an unknown id → 404. No live download client, so removals were only tested against the fake *arr.

- **S23:** `Totp.cs` (own RFC 6238 + base32, checked against the RFC appendix B vectors), `UserEndpoints.cs` (`GET /api/user`, `PUT /username`, `PUT /password`, `POST /2fa/setup|verify|disable`), login's code step in `Auth.cs`, migration `TwoFactor` (`totp_secret`, `totp_pending_secret`, `totp_last_step`). New dependency **QRCoder 1.9.0** (MIT) for the QR PNG; rules in SPEC D-22. UI: `TwoFactorSetup.svelte` shared by the User page and the wizard's 2FA step (now real, still skippable); Login swaps to a code field when the server says `two_factor_required`; `ApiError.data` carries the error body.
- **S23 tests:** `TestSocket` (an `IStartupFilter` in TestApp.cs, moved from AuthModeTests) gives each test client its own address so the shared 5-per-minute limit doesn't trip multi-step tests. Totp: RFC vectors, base32, drift edges (±1 step only), replay/junk. API: login without/with wrong/right code and replay from another client, no hint before the password is right, verify/disable rules, password change ending the other session, username change re-issuing the cookie, 403 for bypassed requests.
- **S23 verified** in the browser: User page → set up → code from the shown key → On; sign out → sign in asks for the code, rejects 000000, accepts the current one. Dev account left with 2FA off.

- **S22:** `ClientAddress.cs` (pure: `Resolve(socket, forwarded, xForwardedFor, trusted)` → `(client, mayBeLocal)`, `IsLocal`) and `Auth.ClientAndBypass`, a middleware between authentication and authorization. It reads general settings once per request, replaces `Connection.RemoteIpAddress` with the resolved client (so the login rate limit and "failed sign-in" logs see the real client behind a trusted proxy), and, when there is no session, signs the request in as a fixed bypass principal (`NameIdentifier = bypass`, no name) in No-login mode, or in Local-bypass mode for a local client. Rules in SPEC D-21. **Deviation from the plan:** not ASP.NET's Forwarded Headers middleware, because its `KnownProxies`/`KnownNetworks` are fixed at start-up while `trusted_proxies` is a live setting. IPv4-mapped IPv6 addresses are treated as IPv4; a plain IP in `trusted_proxies` means /32 or /128.
- **S22 UI:** Layout already hid User and Sign out outside Login mode (S13). The "takes effect in a later version" notes are gone (Setup, Settings); Settings shows which ranges count as local and the trusted-proxy hint for Local bypass; saving Settings calls `refreshSession()`, so a new mode applies at once (Login → sign-in page; no account → wizard).
- **S22 tests:** a 26-row table (`ClientAddressTests`: IPv4/IPv6 ranges and their edges, untrusted peers with forwarding headers including LAN claims, trusted single IP and CIDR, chains of proxies, spoofed left hops, `Forwarded` with quotes/brackets/ports/obfuscated ids) plus `AuthModeTests` end to end via an `IStartupFilter` that sets the socket address from a test header: Login on the LAN, Local bypass × socket × XFF × trusted proxies, No login with and without the CSRF header, a session keeping its username, and No login → Login without an account reopening the wizard. Test hosts have no socket address, so they are never local and the earlier tests are unchanged.
- **S22 verified** in the browser (localhost): Settings → Local bypass → User link and Sign out disappear; after `POST /api/auth/logout` Home still opens (`authenticated: true, username: null`); Settings → Login → sent to the sign-in page. Dev DB left in Login mode.

- **S21:** `Engine/StateEndpoints.cs`. `GET /api/state/summary` → `{research_after_hours, instances: [{instance_id, app, name, tracked, in_cooldown, next_eligible_at}]}` for every live, supported instance (zeros without rows). STATE-06's "oldest/next item becoming eligible" is one value: `next_eligible_at` = oldest in-cool-down `last_searched_at` + `research_after_hours` (null when nothing is cooling). `POST /api/state/reset` (body `{instance_id}` / `{app}` / none = all) → `{deleted: n}`. The body parsing is shared with `/api/stats/reset` as `StatsEndpoints.ReadResetScope` (stats reset still answers 204).
- **S21 pruning:** `HistoryPruner` became `DailyPruner` (own file): `PruneHistory` (HIST-05) plus `PruneState` (STATE-07: rows older than max(`research_after_hours`, 30 days)), at start-up and every 24 h.
- **S21 UI:** `pages/Settings.svelte` is one form (Save/Reset only when dirty, leave-warning via `setDirty('settings')`, client checks + server field errors) with fieldsets System (verbose logging; server time, TZ, version), Stateful management (re-search hours, per-instance summary table, Reset all state with confirm), Security (sign-in mode with the No-login warning and the "takes effect in a later version" note until S22, SSL verify, trusted proxies as a textarea: one per line, commas or spaces also split), Advanced (timeout, command wait delay/attempts, max queue) and History (retention days). `SearchFields`/`Field`/`checkFields` are now generic over the key type so this page reuses them. Instance cards on the Apps page got **Reset state** (confirm, shows the number of items forgotten). The per-instance summary (STATE-06) is shown in the Settings table only, not on each card.
- **S21 verified** in the browser on the dev DB: 9999 hours → "Must be between 1 and 8760." and Save blocked; 72 + proxy `not-an-ip` → server error under the field; `172.18.0.0/16` → "Saved." and the API returns both values; Reset all state and the card's Reset state each asked first and reported 0 items (the dev DB had none; counts are covered by tests). Dev settings restored to defaults afterwards.

- **S20:** `HistoryEndpoints.cs`. `GET /api/history?app=&instance_id=&search=&page=&page_size=` → `{entries, total_entries, total_pages, current_page}`; each entry has `id, timestamp, display_name, entity_key, instance_id, instance_name, app, operation, items_in_command, how_long_ago`. `app` is a supported app or `swaparr` (else 400). Newest first (`timestamp`, then `id`). Search lowers the term and matches `display_name`, `entity_key` (the "ID" column) and instance names (matched in memory, then filtered by id); SQLite `lower()` only folds ASCII (shortcut comment). `page_size` clamps to the largest allowed size not above the request (min 10, default 20); `page` clamps to 1..`total_pages`, and an empty result is page 1 of 1. Instance names are joined at read time, with `(deleted)` for soft-deleted instances (CFG-05/07). `DELETE /api/history?app=&instance_id=` → `{deleted: n}`. Snake-case query names need `[FromQuery(Name = …)]` in minimal APIs (camelCase parameters don't bind `page_size`).
- **S20 retention:** `HistoryPruner` (hosted service) deletes rows older than `history_retention_days` at start-up and then every 24 h on `TimeProvider`; errors are logged and retried next day. S21 can fold STATE-07 pruning into it. Migration `HistoryIndexes` adds `history(timestamp)` and `history(instance_id)`.
- **S20 UI:** `pages/History.svelte`: app filter (All, Sonarr, Radarr, Lidarr, Swaparr), search (300 ms debounce, resets to page 1), page size, table *Processed information · Operation · ID · Instance · How long ago* (full time on hover), Previous/Next with "Page N of M", Clear for the current app filter with `confirm()` (UI-06), loading and empty states. No instance filter in the UI (the API has one).
- **S20 verified** in the browser on the dev DB with the three S18 Lidarr entries: "(deleted)" instance names, search "DUMMY" and "artist:2" each found 1, Radarr filter showed the empty state, Clear on Lidarr asked "Clear all Lidarr history?" then "Cleared 3 entries."

- **S19 skipped: Readarr dropped (owner decision, SPEC D-20, resolves Q-7).** `lscr.io/linuxserver/readarr:develop` has no amd64 manifest any more; the newest tags are `0.4.18-develop` / `0.4.19-nightly` from June 2025, and hotio's are gone. 0.4.18.2805 starts, but every author lookup fails (`api.bookinfo.club` no longer resolves), so its wanted lists can only be empty. Instead of a strategy: `ArrApps.Supported` (Sonarr, Radarr, Lidarr) now drives `ParseApp` (so `/api/apps/readarr/*`, run-now and test-connection answer 404/400), `GET /api/stats`, the Supervisor and `InstanceLoop.IsRunnable`; `Logging.Apps` has no `readarr` file; the UI's `AppName`, sidebar, Home, App routes and Logs sources drop it. The `Readarr` enum value, its `app_defaults` row and the v1 API version stay, so no migration; `/api/status` and `/api/hourly-caps` would still list a leftover Readarr instance (the UI ignores it). To bring it back with a maintained fork: add it to `ArrApps.Supported` and the UI lists, then implement §6.3 Readarr.

- **S18:** `Engine/Strategies/LidarrStrategy.cs` reads all of `wanted/missing` / `wanted/cutoff` (`includeArtist=true`, `monitored=true` when monitored_only, 1000 per page). Monitored = album **and** embedded artist (HUNT-21); future/undated dropped on `releaseDate` (D-6). **Artist mode:** albums are filtered with the artist key as the cool-down key (so a recent artist drops out whole), grouped by artist, then `missing_count` artists are sampled; one `ArtistSearch` per artist, no wait, 0.1 s gap on `TimeProvider` (`HuntContext.Clock` added); history `<Artist>` with `items_in_command` = albums covered; records `artist:{id}` and each covered `album:{id}`. **Album mode / upgrade:** one `AlbumSearch` for the batch, +1 per album, history `<Artist> - <Album>` per album. Upgrade has no future filter (cutoff-unmet albums already have files). Decisions in SPEC D-19.
- **S18 verified live** against a throw-away `linuxserver/lidarr` (**Lidarr 3.1.6**, not v2; two artists, 8 missing albums): artist mode with count 1 → `ArtistSearch` for Massive Attack completed, "Searched 5 missing"; album mode with count 2 → one `AlbumSearch` [1, 2] (Portishead) completed, Massive Attack's albums skipped as recently searched; stats `hunted` 7. Cutoff and upgrade were not checked live (no files in the library).

- **S17:** `Dockerfile` (node:22-alpine UI build → SDK 10 `dotnet publish -a $TARGETARCH` on `$BUILDPLATFORM`, so arm64 is cross-compiled, not emulated → `mcr.microsoft.com/dotnet/aspnet:10.0`, Ubuntu 24.04 with tzdata + ICU). The runtime stage has no `RUN`, so the CI arm64 build needs QEMU only for the manifest. `ASPNETCORE_HTTP_PORTS` is cleared so `PORT` alone decides the port. Healthcheck uses bash `/dev/tcp` (no curl in the image).
- **S17 entrypoint** (`docker/entrypoint.sh`, `.gitattributes` keeps it LF): `umask 077` (files 0600, dirs 0700, SEC-10). As root: refuse `PUID`/`PGID` 0, `chown -R` + `chmod -R go-rwx` `/config`, then `setpriv` to `PUID:PGID` (default 1000:1000). With `user:`: exit with a clear message if `/config` isn't writable (otherwise SQLite crashes with "unable to open database file").
- **S17 CI:** a `docker` job builds linux/amd64 + linux/arm64 with Buildx and the GHA cache but **doesn't push**: no registry chosen yet (ghcr.io would be the obvious one; owner decision). `docker-compose.yml` in the repo builds from the checkout.
- **S17 verified** locally with Docker 29.10.1 (amd64 only; arm64 is left to CI): `docker compose up` → healthy, `GET /api/auth/mode` `setup_required: true` and `/setup` serves the UI; setup → `docker compose restart` → still signed in with the same account (data and key ring persist); process uid 1000, `/config` files `0600`, dirs `0700`; `TZ=Europe/Amsterdam` shows in `/api/system/info` and log times; `user: 1234:1234` on a pre-chowned volume works, and on a root-owned one exits with the message; `PUID=0` refused; `docker stop` takes 1 s. **Idle memory: ~66 MB, ~0.4 % CPU** (no instances; S28 measures 36 instances). Image ~365 MB uncompressed.

- **S16:** `LogEndpoints.cs`: `GET /api/logs/stream?app=all|system|<app>&instance=<id>` (session required). `LogTail` polls the newest `{stem}*.log` once a second (read-only, `FileShare.ReadWrite|Delete`), returns complete lines only (≤ 100 per file per poll), drains the old file before following a roll-over, and restarts at 0 on truncation. Backlog: the last 5 KB of each file, merged by line timestamp, trimmed to 5 KB total, first cut-off line dropped. `all` mode prefixes `[SYSTEM]`, `[SONARR]`, … (Swaparr included). Each line is one `data:` event; `: keep-alive` after 15 s of silence; 11th open stream → 429 (count per host, not static). Streams end on client disconnect or `ApplicationStopping` (ARCH-06). Bad `app` → 400, unknown instance → 404.
- **S16 instance filter:** `instance=<id>` resolves to that instance's app log (so `app` must be `all` or that app, else 400) and keeps entries tagged ` - [<name>] `; continuation lines (stack traces) follow their entry. Names are matched as text, so a renamed instance's older lines no longer match; deleted instances can still be filtered.
- **S16 UI:** `pages/Logs.svelte` (`EventSource`): source (All, 4 apps, Swaparr, System), instance (from `/api/status`, loaded once per visit), minimum level, search with match count + clear, auto-scroll, clear view, Live/Reconnecting/Disconnected badge (a refused stream re-checks the session, then retries in 5 s). Level filter and search are client-side; keeps the last 5000 lines; rendered as text in a `<pre>`.
- **S16 verified** in the browser on a fresh dev DB: backlog of the system log on open, live `[RADARR]` lines from an unreachable Radarr instance after Run now, Radarr + instance + "Warnings and errors" showed only the Offline line, search "next cycle" → 1 matching. The 429 limit is covered by a test, not checked by hand.

- **S15:** `Engine/StatsEndpoints.cs`: `GET /api/stats` (all four apps always present, every live instance listed, zeros without a stats row), `POST /api/stats/reset` (`{instance_id}` / `{app}` / no body = all; body read by hand because a JSON parameter makes routing skip body-less requests, which then hit the page fallback as 404), `GET /api/hourly-caps` (`commands_this_hour`, `items_this_hour`, `limit` = override or cap, plus `hourly_cap` and `cap_override`). `HuntContext.HourStartOf(clock)` is the one place that computes the cap bucket.
- **S15 UI:** `pages/Home.svelte` polls status, stats and caps every 30 s and 3 s after any action. Per app card: totals, Run now (all enabled), Reset counters (confirm). Per instance row: Online / Offline / Disabled / Paused / Not checked yet badge, hunting now / next cycle, hunted & upgraded, cap bar (green, amber ≥ 80 %, red at limit; "scheduled limit" badge when `cap_override` is set), Run now, Pause/Resume, last result. Unconfigured apps are dimmed with an "Add an instance" link.
- **S15 verified** in the browser with a throw-away Sonarr (Firefly) and an unreachable Radarr: one Run now → "3 hunted", cap 1/5 green; three more → 12 hunted, 4/5 amber; Radarr row Offline with "Connection refused or host unreachable."; Pause → Paused + Resume; Reset counters → 0 (cap usage unaffected).
- **S14:** UI only; the S04–S06 API was enough. `pages/AppPage.svelte` (one per app, keyed so switching apps remounts) = `components/DefaultsForm.svelte` (collapsible) + one `components/InstanceCard.svelte` per instance; field definitions and help texts live in `lib/settings.ts` (`searchFields(app)`), rendered by `components/SearchFields.svelte`; `components/Help.svelte` is the "?" tooltip (CSS `attr(data-help)`, no HTML). "Add instance" makes a local, unsaved card prefilled from App defaults or another instance ("settings from"); nothing is POSTed until Add is pressed. The API key field is write-only (empty = keep). Number fields are checked in the browser too (`checkFields`), server field errors show under each field (CFG-01).
- **S14 UI-03/06:** `lib/dirty.svelte.ts` tracks dirty forms; `navigate()` and back/forward ask before leaving, `beforeunload` warns on tab close; auth redirects pass `force`. Remove asks with `confirm()` (S21's "Reset state" is not here yet; cap usage is on Home (S15): the card shows online/version, paused/running/next cycle and the last result, polling `/api/status` every 5 s).
- **S14 verified** in the browser against a throw-away Sonarr 4.0.20: Add → URL with trailing `/` (normalised on save) + key → Test connection "Connected: Sonarr 4.0.20.3014" → out-of-range cap shows "Must be between 1 and 500." and blocks Save → Add → status "next cycle …" → Run now → "Online (v4.0.20.3014) · … · last: Nothing to search". Leave-with-changes and Remove confirmations checked with a stubbed `confirm`. Note: a browser holding an antiforgery cookie from a deleted key ring causes one `DefaultAntiforgery` ERROR log line, then gets a fresh token.
- **S13:** `ui/` is Svelte 5 + Vite 8 + TypeScript 6 (svelte-check doesn't support TS 7 yet), no router or UI library: `lib/router.svelte.ts` (history API + link interception), `lib/session.svelte.ts` (auth mode state), `lib/api.ts` (JSON fetch, CSRF header, 401 hook, `ApiError.fields` for validation errors). `App.svelte` sends the browser to `/setup` while no account exists, to `/login` while signed out, and away from both once signed in (`session.wizard` keeps the wizard open after the account step). Pages other than Home, Login and Setup are placeholders. `npm run build` runs `svelte-check --fail-on-warnings` first and writes to `src/RnHuntarr/wwwroot` (gitignored; CI builds it with Node 22).
- **S13 hosting:** `Auth.UseAuth` now serves static files right after the security headers (so assets need no session; `/assets/*` immutable), and `MapPages` serves `index.html` with `no-cache` for `/login`, `/setup` and any other non-API path (signed in). Without a build the pages answer a plain-text hint. A test scans `ui/src` for `{@html}` / `innerHTML` (SEC-06).
- **S13:** The setup wizard saves the auth mode with `PUT /api/settings/general`; choosing a bypass mode shows that it takes effect in a later version (S22), and No login shows the warning. The 2FA step is a "skip for now" placeholder until S23. Verified in the browser on a fresh DB: setup → mode → skip 2FA → empty Home → sign out → wrong password (generic error) → sign in; mobile menu at 375 px.
- **S12:** `Auth.cs` holds services, middleware and endpoints; `Data/User.cs` the single-row `user` table (+ `Auth` migration). Decisions in SPEC D-18. Endpoints: `GET /api/auth/mode` → `{mode, authenticated, setup_required, username}`; `POST /api/auth/setup` `{username, password}` (3–64 / 8–1024 chars, 409 once an account exists, signs in); `POST /api/auth/login` (generic 401 `Invalid username or password.`, case-insensitive username); `POST /api/auth/logout` → 204. All other endpoints need a session (fallback policy); open: `/ping`, `/api/auth/*`, `/login`, `/setup`. Unauthenticated API → 401 `{error}`, pages → 302 `/login`.
- **S12 for S13 (UI):** call `GET /api/auth/mode` first (it also sets `XSRF-TOKEN`), then send `X-CSRF-Token: <XSRF-TOKEN cookie>` on every POST/PUT/DELETE. After login/setup/logout the token changes (it is bound to the user), so always read the cookie fresh. CSP allows `'unsafe-inline'` styles only, no inline script.
- **S12:** auth_mode `local_bypass` / `no_login` are still treated as Login until S22. Data Protection keys are stored unencrypted next to the DB (Linux logs a one-time "no XML encryptor" warning); the DB is equally sensitive, so not worth a certificate. Tests: `TestApp.Api()` returns a client that runs setup/login as `tester` and sends the CSRF header; `Api(signIn: false)` for anonymous. The suite takes ~8 s now (bcrypt cost 12 per test app).
- **S11:** `shows` missing mode in `SonarrStrategy`. It drops unmonitored (when monitored_only) and recently searched series (`series:{id}`) **before** inspecting, shuffles, then calls `episode?seriesId=` for at most 50 series, stopping once `missing_count` series with missing episodes are found (HUNT-28; fewer calls than upstream's "inspect 50, then sample"). Missing = `!hasFile`, monitored when monitored_only, aired when skip_future (undated waits). One `EpisodeSearch` per series, waited for; records the series key and every episode, history per episode plus `<Series> - Complete Series (N episodes)`, `hunted` +N, one cap unit. Episode-level recency is not checked in this mode; the series key is the cooldown. An unknown mode (only possible by editing the DB) logs a warning. Verified live on Sonarr 4.0.20 (Firefly 13, then Sherlock 12 in the next cycle).
- **S10:** `season_packs` mode in `SonarrStrategy`. Missing reads all of `wanted/missing` (1000 per page), drops unmonitored episodes/series (when monitored_only) and, when skip_future, unaired or undated episodes **before** grouping, so a season with only unaired missing episodes is left out (DEF-09) and K counts aired episodes only. Seasons (`season:{seriesId}_{season}`) go through `hunt.Select`, so recently searched seasons are skipped in both directions (DEF-09). Upgrade samples `10 × upgrade_count` episodes with the S09 random-page sampler (unaired always dropped), so `upgraded` counts the sampled episodes, not the whole season. Each `SeasonSearch` is waited for, records the season key plus every episode, and writes one history entry.
- **S10 verified live** on a fresh `linuxserver/sonarr` (4.0.20): two missing season packs and one upgrade pack, all completed. (Docker Hub/lscr rate-limits pulls now and then; retry after a minute.)
- **S09:** `SonarrStrategy` handles `episodes` mode for missing and upgrade: read the total (`pageSize=1`), shuffle page numbers, fetch random pages of 100 (`includeSeries=true`) until `hunt.Select` has the count or 3 pages are read, then one `EpisodeSearch` per series with `wait: true`. One cap unit per series command; history, state and `hunted`/`upgraded` per episode. Upgrades pass `skipFuture: true` (unaired and undated always dropped). History name: `Series - S01E02 - Title`.
- **S09:** Live finding: Sonarr's wanted lists already leave out unaired episodes and default to monitored only (D-17).
- **S09 verified live** against a throw-away `linuxserver/sonarr` (**Sonarr 4.0.20**): one 5-episode `EpisodeSearch` plus one upgrade, both completed. Fixtures `tests/Fixtures/sonarr/wanted-missing.json` / `wanted-cutoff.json` recorded from it; tests page them through the fake.
- **S08:** `RadarrStrategy` uses `wanted/missing` / `wanted/cutoff` (`monitored=true` when monitored_only), all pages at 1000 per page via `ArrClient.GetAllPages`. On a 404 it falls back to `movie` (missing = `!hasFile`) and, for upgrades, `qualityprofile` ranks: items are listed lowest → highest, and members of a group share the group's rank, with the group id (≥ 1000) ranked too, so a group cutoff works (DEF-07). One `MoviesSearch` per movie, no wait. History name is `Title (Year)`.
- **S08 verified live** against a throw-away `linuxserver/radarr` container, which is **Radarr 7.0.3**, not v5: both wanted endpoints exist there. Fixtures in `tests/Fixtures/radarr/` were recorded from it (trimmed). `release_type` picks `physicalRelease` / `digitalRelease` / `inCinemas` for the future filter; an empty date counts as undated (D-6).
- **S08:** `HuntContext.Search` now logs `Searching for missing|upgrade: <names>` at INFO, so the app log shows each search. `HuntHarness` (tests) wraps the in-memory DB, fake clock and fake *arr; S09–S11 strategy tests should reuse it.
- **S07:** New tables `searched_entities` (PK instance, type, key), `hourly_caps` (PK instance, hour_start), `history` (autoinc id) and `stats` (PK instance; `hunted`, `upgraded`). Timestamps are UTC `DateTime` (marked UTC on read), not `DateTimeOffset`, so SQLite comparisons translate. No indexes yet; S20 should add `history(timestamp)` / `history(instance_id)` when it adds the queries.
- **S07 cap hour:** `hour_start` is the start of the **local** clock hour (container `TZ`) stored as UTC, so the bucket rolls over at local `:00` even in half-hour zones (tested with Asia/Kolkata). The cap is checked by reading the bucket before every command (CAP-02); CAP-03 warns once on crossing 80 % (ceil) and once on reaching the limit.
- **S07 for S08–S11 (how strategies work):** implement `IHuntStrategy` (`App`, `HuntMissing`, `HuntUpgrade`) and register it in DI. Use `hunt.Select(candidates, count, key, monitored, released, skipFuture?)`: it applies monitored_only (item and parent: pass one predicate), skip_future (future **or undated** dropped, D-6; pass `skipFuture: true` to force it, e.g. HUNT-SN-4) and recently-searched, then samples at random (HUNT-28). For a group key (season/series/artist/author), filter groups with `hunt.IsRecent("season:12_1")`. Send each command with `hunt.Search(op, command, items, searchedKeys, historyItems, wait, ct)`; it returns false when the cap is used up, so stop. `searchedKeys` are full keys (`episode:123`, `season:12_1`, …) including group keys; `items` is the STAT-01 item count; each `HistoryItem` becomes one history row with `items_in_command = items`. Keys searched this cycle count as recent for the rest of the cycle.
- **S07 hunt step:** `HuntStep` replaces `NoHunting`. Order: cap gate → queue gate (instance `max_download_queue_size`, else general; −1 disables; read errors → hunt anyway) → missing if `missing_count > 0` → upgrade if `upgrade_count > 0`. An exception in one strategy is logged and noted in `last_result`; the other still runs. Status text: `Hourly cap reached (N of M)`, `Queue full (Q of M)`, `Nothing to search`, or `Searched X missing, Y upgrades (Z commands)`. An app with no registered strategy just reports OK.
- **S07:** Deleting an instance now also deletes its `searched_entities`, `stats` and `hourly_caps` rows; history stays (CFG-07, STATE-08). S24 must add Swaparr strikes to the same DELETE handler.
- **S07 tests:** `TestRandom` now clamps to the requested range, so it can also drive `Random.Shuffle`. Bookkeeping tests use in-memory SQLite plus a `ListLogger` to assert log lines.
- **S06:** `Engine/`: `Supervisor` (singleton + hosted service) keeps one `InstanceLoop` task per runnable instance (enabled, URL and key set, not deleted). It reconciles on every `SettingsChanged` event and every 15 s, and forwards the event to the affected loop (`null` → all loops). A faulted loop restarts after 5 s, doubling per crash up to 5 min (checked at the next reconcile, so restarts can lag by up to 15 s). Shutdown cancels all loops and waits at most 8 s (real time); `HostOptions.ShutdownTimeout` is 9 s (ARCH-06).
- **S06 loop:** jitter 0–30 s (HUNT-14), then repeat: reload instance + general settings (HUNT-01; on DB error retry in 60 s) → exit if no longer runnable → sleep until due (re-planned after every wake, D-16) → pause gate (HUNT-03: waits with no timeout until a settings change, e.g. resume) → cycle → record. Run-now skips the remaining sleep or jitter. A cycle is `GetSystemStatus` (HUNT-04), then `IHuntStep.RunAsync` (`NoHunting` until S07 replaces it). A failed connection check marks the instance offline and skips the hunt; a hunt error is logged and shown in `last_result` but the instance stays online. Every loop logs inside `BeginAppScope(app, name)`, so lines land in `{app}.log`.
- **S06 API:** `GET /api/status` lists every non-deleted instance with `state` = `stopped` (no loop: disabled, no URL/key, or crashed) | `idle` (jitter or paused) | `running` | `sleeping`, plus `online`, `version`, `last_result`, `last_cycle_at`, `next_cycle_at`. `online` is the last cycle's result, not a live probe (STAT-03's "≤5 s check" is left to S15 if the dashboard needs it). Run-now responses: `{instance_id, result}` with `started`/`already_running` (200) or `paused`/`not_running` (409); `POST /api/run-now/{app}` returns a list covering the app's enabled instances. Pause/resume return 204.
- **S06 for S07:** `IHuntStep.RunAsync(instance, general, client, ct)` is the hook for HUNT-05..08; return a short status text (or null for "OK"). HUNT-13 (run-now still honours cap and queue) is automatic once those gates live in the hunt step. Swaparr (S24) must run after the hunt step even when it was gated, and not when paused.
- **S06 tests:** `TestApp` now always routes *arr HTTP to a `FakeArr` (no network in tests) and takes an optional `FakeTimeProvider` plus a jitter function (`TestRandom`). Engine tests poll with a 5 s real-time cap while advancing fake time.
- **S05:** `Arr/ArrClient.cs`: `ArrClient` is created per use by `ArrClientFactory.Create(instance, general)`, which picks the named HttpClient `arr` or `arr-no-ssl-verify` by `ssl_verify`. Both have no HttpClient timeout; `api_timeout` is a per-request CancellationTokenSource on the injected `TimeProvider`, so fake-clock tests drive timeouts, back-offs and command polling. A timeout surfaces as `TimeoutException`; caller cancellation stays `OperationCanceledException` (HUNT-27).
- **S05:** HUNT-26 retries apply to `GetPage` only, and only to transient errors (no response, timeout, 5xx); 4xx is not retried. `WaitForCommand` waits *then* polls, `attempts` times; a failed poll counts as an attempt; `completed` → Completed, `failed`/`aborted` → Failed. `PostCommand` throws if the response has no command id, so HUNT-23 bookkeeping only runs for accepted commands.
- **S05 (SEC-09):** redirects are not followed (a 3xx becomes "Redirected (302); enter the final URL instead"). Test-connection returns 200 `{success, message, version}` for every probe outcome and 400 only for bad input. Messages come from `ArrErrors.Describe` and never echo response bodies. A stored key (`instance_id`) is only reused when the request's app and URL match the saved instance, so it can't be sent to a new host; changing the URL means re-entering the key. A server reporting a different `appName` (e.g. Sonarr when testing Radarr) fails the test. Test-connection uses the full `api_timeout` (up to 600 s); revisit if the UI needs a shorter cap.
- **S05:** `System.Net.Http.HttpClient` logs are at Warning (otherwise one INFO line per request). `ArrClient` logs each request at DEBUG (key is in a header, never in the URL) and retries at WARNING.
- **S05 fixtures:** `tests/Fixtures/<app>/` are hand-written in the current API shapes (see its README), not recordings. S08+ should replace or extend them with real recordings; nothing here was checked against a live *arr yet. The DNS, refused and 404 messages were checked against real sockets.
- **S04:** PUT and POST bodies are **partial**: the request's fields are overlaid on the current value (POST: on the app defaults, CFG-02), then validated as a whole. Unknown and read-only fields (`has_api_key`, `id`) are ignored, so the UI can send back what it got. Type errors and `null` for a non-nullable field are 400s for that field (`RespectNullableAnnotations`). Errors use the standard `ValidationProblem` shape: `{"errors": {"field": ["message"]}}`; the 10th instance reports under the key `instances`.
- **S04:** `api_key` is write-only (SEC-07): responses carry `has_api_key` only. On PUT, `api_key` absent or `null` keeps the stored key; a string (including `""`) replaces it. The instance PUT can't change `id`, `app`, `paused` or `cap_override`; those belong to the pause/resume (S06) and cap-override (S26) endpoints.
- **S04:** New instances are named `<App> N` with the lowest free N unless a name is given. Name and `api_url` uniqueness are case-insensitive among the app's non-deleted instances; empty URLs may repeat. Soft delete sets `deleted_at` and blanks the stored key; the name, URL and slot become free again. Enums are serialised as lowercase strings (`"sonarr"`).
- **S04 for S07/S24:** deleting an instance must also delete its state, stats (S07) and strikes (S24) rows (CFG-07, STATE-08); hook into the DELETE handler in `SettingsEndpoints`.
- **S04 for S06:** `SettingsChanged` (singleton) raises `Changed(Guid? instanceId)` after every successful save: `null` for general/swaparr/app-defaults, the id for an instance create/update/delete. It's a plain .NET event raised on the request thread, so handlers must be quick (e.g. signal a wake-up).
- **S04 shortcut:** the 9-instance check is count-then-insert, not atomic across simultaneous requests. Acceptable for a single-user UI.
- **S03:** Serilog via `Serilog.AspNetCore` (`AddSerilog(..., preserveStaticLogger: true)`, so parallel test hosts don't share `Log.Logger`). Code logs through `ILogger`; `logger.BeginAppScope(app, instanceName)` routes everything in the scope to `{app}.log` and prefixes lines with `[instance]`. Events with no app go to `rn-huntarr.log` (the "system" log for LOG-03). `swaparr` is a log app of its own.
- **S03 deviation:** redaction (LOG-05) is done in the line formatter on the fully rendered line (message, properties *and* exception text) instead of an enricher, which can't reach exception messages. It masks any 32-hex token (*arr keys) and the value after `api_key=`/`apikey:`/`X-Api-Key:`. Dashed GUIDs and 40-hex torrent hashes are kept.
- **S03:** Level names are Python-style (`DEBUG`/`INFO`/`WARNING`/`ERROR`/`CRITICAL`) per LOG-01's example; the logger field is the app name, or the `SourceContext` for system events. `Microsoft.*` stays at Warning even in debug mode (EF SQL logging is too noisy); `Microsoft.Hosting.Lifetime` stays at Info. The `Logging` section in appsettings.json is gone (unused with Serilog).
- **S03 for S04:** CFG-10 — call `LoggingLevelSwitch.ApplyDebugMode(settings.DebugMode)` (singleton in DI) after saving general settings. Startup already applies the stored value.
- **S03 for S16:** files are created on the first event of that app, so a stream must handle a missing file. Size rolling renames: the active file becomes `sonarr_001.log`, `sonarr_002.log`, … (Serilog keeps the 5 newest), so tail the newest `sonarr*.log`, not always `sonarr.log`.
- **S02:** Persistence is **EF Core 10 + SQLite** (`Microsoft.EntityFrameworkCore.Sqlite`); migrations live in `src/RnHuntarr/Data/Migrations`, created with the repo-local tool (`dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/RnHuntarr --output-dir Data/Migrations`). `HuntarrDb.Initialize()` runs `Migrate()` at startup and inserts any missing settings rows with built-in defaults. Tables and columns are snake_case (set in `OnModelCreating`); `ArrApp` is stored as a lowercase string; `trusted_proxies` is a JSON text column.
- **S02 convention:** when a later migration adds a settings column, give it the built-in default in the migration (`defaultValue:`), not EF's `0/false`, so existing rows get the right value (CFG-02).
- **S02:** CFG-02 is implemented as: built-in defaults = C# property initialisers; missing `general_settings`/`swaparr_settings`/`app_defaults` rows are re-seeded from them; a new instance copies its app's defaults (`AppDefaults.NewInstance`). Filling *partial API input* from those defaults is S04's job.
- **S02:** Validation is DataAnnotations + `IValidatableObject`, run through `SettingsValidator.Validate`, which returns `{snake_case_field: [messages]}` for S04's 400 responses. App-specific keys that don't apply to an app must be `null` (e.g. `release_type` on Sonarr is an error, not ignored). Limits not in the spec, chosen for SEC-11: `name` 1–100 chars, `api_key` ≤ 200 chars, `cap_override` 1–500 (same as `hourly_cap`), `max_download_time` number must be ≥ 1, `ignore_above_size` unit is case-insensitive. `api_url` is normalised in its setter (trim, strip trailing `/` `\`).
- **S02:** `auth_mode` values are `login | local_bypass | no_login` (SPEC §5.2 updated). `command_wait_delay/attempts` keep §5.2's min 1, so HUNT-24's "≤ 0 = don't wait" can only come from code, not settings.
- **S02 for S07+:** `instances.deleted_at` is a `DateTimeOffset` stored as TEXT; EF's SQLite provider can't translate ordering/comparison on `DateTimeOffset`. Fine for null checks; for time-compared columns (`last_searched_at`, `hour_start`, history timestamps) use `DateTime` UTC or unix seconds.
- **S02:** Package versions are pinned (EF/ASP.NET 10.0.16). Instance names are not unique in the schema; S04 enforces uniqueness among non-deleted instances in code so a soft-deleted name can be reused.
- **S01:** License is **MIT** (owner decision, OPS-07). `global.json` pins SDK 10.0.x (`latestFeature`) because .NET 11 SDKs may also be installed. `Directory.Build.props` sets `TreatWarningsAsErrors` so "no warnings" is enforced by the build. Solution uses the `.slnx` format.
- **S01:** API JSON is `snake_case` globally (`ConfigureHttpJsonOptions`), matching the spec's field names (`has_api_key`, `commands_this_hour`, …).
- **S01:** `TimeProvider` is registered as a DI singleton; later slices take it from DI so tests can swap in `FakeTimeProvider`. Endpoint tests use `WebApplicationFactory<Program>` with `CONFIG_DIR` pointed at a temp dir.
- **S01 follow-up (S17/S27):** `/api/system/info` `timezone` is `TimeZoneInfo.Local.Id`, which is IANA on Linux/Docker but a Windows ID (e.g. "Alberta Standard Time") on Windows dev boxes. Fine for the container; convert if Windows ever matters.
