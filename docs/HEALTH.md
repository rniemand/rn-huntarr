# Health overview — specification (`HEALTH`)

Status: **built** (H1–H3) on `feature/health`, before `docs/NOTIFY.md`, which uses its issues as one of its events.
§3 is folded into `docs/SPEC.md` as §25.

## 1. Goal

Sonarr, Radarr, Lidarr and Prowlarr each keep a list of their own problems (an indexer failing, a root folder
missing, a download client unreachable, imports failing), and SABnzbd keeps a list of warnings. Today the user only
sees them by opening each app. Show them in RnHuntarr: a badge on each instance card on Home and on the app pages,
and the full list one click away, linking to the app's own help for each issue.

## 2. What exists (audit)

| Piece | Where | Notes |
|-------|-------|-------|
| Instance online/offline and version | `InstanceLoop` → `Supervisor.StatusOf` → `GET /api/status` (`InstanceStatusDto.Online`, `Version`) | Only updated once per hunt cycle (can be 15+ min), and not while paused. |
| *arr reachability every minute | `Arr/HistoryWatcher` (`_failing`, CACHE-05) | Every Sonarr/Radarr/Lidarr instance with a URL and key, paused or not. |
| Home instance cards | `ui/src/components/InstanceCard.svelte` (status line: "Online (vX)", "Offline", "Not checked yet") | Polled on Home by the Refresh settings (status 30 s). |
| SABnzbd cards | `SabnzbdCard.svelte`, `SabnzbdClient` (`mode=queue`, `server_stats`, `history`) | No warnings call yet. |
| Prowlarr | `ProwlarrEndpoints` (`system/status`, `X-Api-Key`) | One instance. |
| *arr client | `ArrClient.Get<T>` with SSL and timeout settings, `ArrErrors.Describe` | Reuse for the health calls. |

The *arrs' health APIs:

| App | Call | Answer |
|-----|------|--------|
| Sonarr, Radarr | `GET /api/v3/health` | `[{source, type, message, wikiUrl}]`; `type` is `ok`, `notice`, `warning` or `error` |
| Lidarr, Prowlarr | `GET /api/v1/health` | same shape |
| SABnzbd | `GET /api?mode=warnings&output=json` | `{warnings: [{text, type, time}]}` (older versions: a list of strings) |

## 3. Requirements

| ID | Requirement |
|----|-------------|
| HEALTH-01 | A background `HealthMonitor` asks every enabled, configured Sonarr, Radarr, Lidarr, Prowlarr and SABnzbd instance (URL and key set, paused or not) for its health every **5 minutes**, and at once when an instance is added or its URL or key changes. Results are kept in memory, per instance: `online`, `checked_at`, `error` (when unreachable) and `issues`. |
| HEALTH-02 | An issue is `{source, level, message, link}`; `level` is `error`, `warning` or `notice` (SABnzbd's `error` → error, everything else → warning); `ok` entries are dropped. `link` is the *arr's `wikiUrl` when it is an http(s) URL, else null. Issues are ordered error, warning, notice, then by message. |
| HEALTH-03 | `GET /api/health` returns every instance's last result: `[{instance_id, app, name, online, checked_at, error, issues, hidden}]` (`hidden` = count of hidden issues). `POST /api/health/check` asks all instances now (at most once per 30 s; a second call within that window returns the current results) and returns the same body. |
| HEALTH-04 | Home: each instance card (and SABnzbd card) shows a badge when it has issues: the count of shown issues, coloured by the worst level (error red, warning amber, notice muted), with the worst message as its tooltip. An unreachable instance shows "Offline" as today (no badge). Clicking the badge opens a dialog with the issue list: level, source, message, and "Help" (opens `link` in a new tab) per issue, plus "Check now" and "Open {App}". |
| HEALTH-05 | The sidebar shows a small dot next to an app that has any instance with errors (red) or warnings (amber), so issues are visible from any page. |
| HEALTH-06 | Notices are hidden by default (Settings → General → "Show notices in health", off); the most common one is "a new version is available", which Docker users update through their image. |
| HEALTH-07 | Any issue can be hidden ("Hide this issue"): stored in the database by instance, source and message, and shown again when it disappears and comes back, or from "Show hidden issues" in the dialog. Hidden issues don't count toward badges or dots. A hidden issue whose message changes (a different indexer named) is a new issue. |
| HEALTH-08 | Status from the health poll also feeds the card's Online/Offline line when it is newer than the hunt loop's, so a paused or sleeping instance no longer shows a stale "Online". The loop's own status (`/api/status`) is unchanged. |
| HEALTH-09 | Health calls use the instance's normal client (SSL verification, timeout, no redirects, SEC-09) and never send or log API keys. A failed call is `online: false` with a sanitised error (`ArrErrors.Describe`); it is logged once per outage, not every 5 minutes. |
| HEALTH-10 | Every change in an instance's issues (an issue appears or clears, the instance goes offline or comes back) raises a `HealthChanged` event in process, which `docs/NOTIFY.md` uses. Nothing is raised for the first result after start-up. |

## 4. Design

- `src/RnHuntarr/Health/HealthMonitor.cs`: a `BackgroundService` plus singleton state
  (`ConcurrentDictionary<Guid, InstanceHealth>`). One loop: every 5 min, all instances in parallel (max 4 at once),
  each with the general API timeout. Woken early by `SettingsChanged` for a new or changed instance, and by
  `POST /api/health/check`.
- `record HealthIssue(string Source, HealthLevel Level, string Message, string? Link)`;
  `record InstanceHealth(Guid InstanceId, string App, string Name, bool Online, DateTimeOffset CheckedAt, string? Error, List<HealthIssue> Issues)`.
- `IHealthSource` per app kind: `ArrHealthSource` (Sonarr/Radarr `v3`, Lidarr `v1`, through `ArrClient`),
  `ProwlarrHealthSource` (`KeyedApi`), `SabnzbdHealthSource` (`SabnzbdClient.Warnings`, new; tolerate both shapes).
- Table `health_hidden` (`InstanceId`, `Key` = SHA-256 of source + message, `HiddenAt`); `POST /api/health/hide`
  `{instance_id, source, message}`, `DELETE /api/health/hide` (same body) to show again. Rows for issues gone for
  30 days are pruned by `DailyPruner`. Deleting an instance deletes its rows.
- Instance kinds: *arr instances are `Instance` rows (app + id); SABnzbd are `SabnzbdInstance` rows; Prowlarr is the
  single `ProwlarrSettings` (use its fixed id). `GET /api/health` returns all three kinds with `app` set to
  `sonarr`, `radarr`, `lidarr`, `prowlarr` or `sabnzbd`.
- `HealthChanged` is a small in-process publisher (like `SettingsChanged`): `event Action<HealthChange>` with
  `{instance, appeared: [issue], cleared: [issue], online_changed: bool?}`.
- UI: `lib/health.svelte.ts` holds `GET /api/health` in a `$state` store, loaded on sign-in and refreshed every 60 s (an open Home page has the apps checked about every 35 s, HOME-10)
  while the tab is visible (the server only checks every 5 min, so this is cheap); the sidebar, Home cards and app
  pages read from it. `HealthBadge.svelte` and `HealthDialog.svelte` (uses `Modal`).

## 5. Notes and risks

- **Load on the apps:** one small GET per instance per 5 min; the *arrs compute health on their own schedule, so
  this is a cached read for them.
- **Prowlarr** has `/api/v1/health` too; include it, since indexer failures are its most common problem.
- **Profilarr** has no health API; leave it out.
- **Noise:** *arrs report some transient issues (an indexer unavailable for a few minutes). Badges show them as the
  *arr does; NOTIFY handles debouncing for messages.
- **Not in scope:** fixing issues from RnHuntarr (e.g. "test all indexers"); history of past issues.

- **H1 decisions.** `Health/HealthMonitor.cs` holds the loop, the sources (as static mappers `ArrIssues`/`SabIssues`
  plus `SabnzbdClient.GetWarnings`) and `HealthChanged`; `Health/HealthEndpoints.cs` the two endpoints. Only
  **enabled** instances are checked (paused ones are). The 30 s throttle applies to "Check now" calls only, so a check
  right after the scheduled one (or right after adding an instance) still asks the apps. While an instance is down its
  issues are empty and nothing appears or clears; when it is back, issues are compared with the last ones seen online.
  The loop is woken by `SettingsChanged` with an instance id (*arr add, edit, pause) and by the SABnzbd and Prowlarr
  save endpoints. Prowlarr's results use the fixed id `HealthMonitor.ProwlarrId`. Setting `HEALTH_BACKGROUND=false`
  turns the loop off (only "Check now" asks); the test host sets it, since the loop's calls would land among each
  test's own fake-app requests. The once-per-outage log line has no test (the test host doesn't capture logs).
- **H2 decisions.** Notices are filtered on the server (`GET /api/health` and `check` leave them out unless
  `health_notices` is on), so the UI never needs the setting; `HealthChanged` still carries them, and NOTIFY ignores
  notices anyway. Results gained `url` (the app's own address, already shown on Home) for the dialog's Open button.
  Home shows one card per app (its primary instance), so its badge is that instance's; the sidebar dot covers every
  instance of the app, and each instance's card on the app page (and SABnzbd's) has its own badge. The UI store is
  `lib/health.svelte.ts`, polled by the layout every minute; one `HealthDialog` in the layout serves every badge.
  Checked in the browser against a fake Sonarr: badge, sidebar dot, dialog with Help links, and a paused instance
  showing Online from the health check.
- **H3 decisions.** "Shown again when it disappears and comes back" is done by dropping a hidden row as soon as a
  check of the reachable instance no longer reports that issue, so there is no "gone for 30 days" timer; the daily
  prune only drops rows of deleted instances (SABnzbd rows go when the SABnzbd instance is deleted; Prowlarr's never
  do). Results carry `hidden_issues` beside the `hidden` count, so the dialog can list them and offer "Show again"
  (`DELETE /api/health/hide`). `HealthChanged` still reports hidden issues; NOTIFY decides whether hidden ones notify.

## 6. Delivery phases

| Phase | Scope | Status |
|-------|-------|--------|
| H1 | `HealthMonitor`, the three sources, `GET /api/health`, `POST /api/health/check`, `HealthChanged`; tests with fake *arr/SAB/Prowlarr answers (both SAB shapes, unreachable, `ok` dropped, ordering, check-now throttle, once-per-outage log) | done |
| H2 | UI: health store, Home badges and dialog, sidebar dots, Online/Offline from health (HEALTH-08); notices setting | done |
| H3 | Hide/show issues (table + migration, endpoints, dialog), pruning, instance delete; README + SPEC §25 | done |

### Test plan (minimum)

- Each source maps the app's answer to issues (levels, `ok` dropped, non-http `wikiUrl` → null).
- Unreachable instance → `online: false` with a sanitised error, logged once per outage.
- `HealthChanged` fires for appear/clear/offline/online, not for the first result.
- Hidden issues are excluded from counts, reappear when the message changes, and are deleted with the instance.
