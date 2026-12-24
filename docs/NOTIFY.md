# Notifications — specification (`NOTIFY`)

Status: **built** (N1–N4). Reverses decision D-8 ("no notifications in v1"). Built on its own branch
(`feature/notify`) after `docs/HEALTH.md`, whose `HealthChanged` event it uses. §3 is folded into `docs/SPEC.md`
§26 (as built, with the decisions below); D-8 is marked superseded and notifications left §2.2's out-of-scope list.

## 1. Goal

Tell the user about the things they would otherwise only find by opening RnHuntarr: an encode failing, the daily
download limit cutting hunting off, an app going down or reporting a problem, and repeated failed sign-ins. Send
them to the services people already use (Discord, ntfy, Telegram, Pushover, email…) without one integration each.

Not a goal: "downloaded" or "imported" messages. Sonarr, Radarr and Lidarr already send those through their own
Connect settings, and doubling them is noise. (Later, at the user's request: `media_ready` and `weekly_summary`,
which group what is new instead of reporting every import. See NOTIFY-12 and NOTIFY-13 in the spec.)

## 2. Event sources (audit)

| Event | Raised where today | Notes |
|-------|--------------------|-------|
| Encode failed | `Transcode/Encoder.cs` (job → `EncodeStatus.Failed`, logged as a Warning) | One per file: an album can fail 12 times at once; needs grouping. |
| Encode queue finished | `Encoder` lanes go idle (`FlushRescans` on the audio lane) | Report once per drained queue: count encoded, failed, space saved. |
| Daily download limit reached | `Engine/DailyDownloadLimit.cs` (logged once per day) | Already once a day. |
| App unreachable / back | `HealthMonitor` (`HealthChanged.online_changed`, HEALTH-10) | Debounce: only after it has been down for a while. |
| Health issue appeared / cleared | `HealthChanged` (HEALTH-10) | Errors and warnings; hidden issues (HEALTH-07) never notify. |
| Failed sign-ins | `Auth.cs` `/login` (logged "Failed sign-in from {Address}") | Count per address in a window. |
| Hunt command failed or timed out | `Engine/HuntContext.cs` (Warning) | Optional event; off by default (noisy on slow indexers). |
| Import scan failed | `EngineEndpoints.Import` (IMPORT) | User-started, already answered on screen; not an event. |

## 3. Requirements

| ID | Requirement |
|----|-------------|
| NOTIFY-01 | Settings gets a **Notifications** tab with up to 5 **targets**. Each has a name, a kind, a URL (or token fields, see NOTIFY-02), `enabled`, and the events it receives (NOTIFY-04). |
| NOTIFY-02 | Target kinds: **Discord** (webhook URL), **ntfy** (topic URL, optional access token), **Apprise** (an Apprise API server URL plus a config key or `urls`; covers Telegram, Pushover, Slack, email and 100+ more), and **Webhook** (POSTs the JSON event of NOTIFY-08 to any http(s) URL, optional header for a bearer token). |
| NOTIFY-03 | Target URLs and tokens are secrets: write-only in the UI and never returned or logged (SEC-07); only http and https, no redirects, the general SSL setting and timeout (SEC-09). Errors shown to the user are sanitised. |
| NOTIFY-04 | Events: `encode_failed`, `encode_finished`, `download_limit`, `app_offline` (and its `app_online` follow-up), `health_issue` (an error or warning appeared; its clearing is sent only if the appearing one was), `sign_in_failed`, `problem_report` (PROB-03), `hunt_command_failed` (off by default). Each target picks its own events; new targets get all except `hunt_command_failed`. |
| NOTIFY-05 | Debounce and grouping: `encode_failed` events within 2 minutes are sent as one message ("3 files failed to encode: …", up to 5 names, then "and N more"); `app_offline` is sent only after the app has been unreachable for **10 minutes** (Settings, 5–120), and `app_online` only if `app_offline` was sent; `health_issue` waits for the issue to still be there on the next check (5 min), so a blip doesn't notify; `sign_in_failed` is sent at the 5th failure from one address within 15 minutes, then at most once an hour per address. |
| NOTIFY-06 | Each message has a title, a body (plain text, no secrets, paths shortened to the file name), a level (`info`, `warning`, `error`) and a link to the relevant RnHuntarr page when Settings → General has a **public URL** set (new optional setting; no link otherwise). Discord uses an embed coloured by level; ntfy sets priority and tags by level; Apprise sends `title`, `body` and `type` (`info`/`warning`/`failure`). |
| NOTIFY-07 | Sending is in the background and never blocks the event's source. A failed send is retried 3 times (30 s, 2 min, 10 min); after that the failure is logged as a Warning and shown on the target ("Last send failed 5 min ago: …"). A failure to notify never raises a notification. |
| NOTIFY-08 | The Webhook body is `{event, level, title, body, link, instance: {id, app, name} or null, at}` (snake_case, UTC ISO 8601). |
| NOTIFY-09 | Each target has **Send test**, which sends a test message at once and returns the result or the sanitised error. |
| NOTIFY-10 | **Quiet hours** (optional, per target): a daily local-time window in which messages of level below `error` are held and sent as one summary when the window ends. |
| NOTIFY-11 | The last 50 messages sent or failed are listed under the targets (time, event, target, result), kept in memory only. |

## 4. Design

- Table `notification_targets`: `Id`, `Name`, `Kind` (enum), `Url` (secret), `Token` (secret, nullable),
  `Events` (comma-separated), `Enabled`, `QuietStart`, `QuietEnd` (nullable `TimeOnly`), `LastError`,
  `LastErrorAt`. New general settings: `public_url` (optional, http/https), `notify_offline_minutes` (default 10).
- `src/RnHuntarr/Notify/`:
  - `Notifier` (singleton): `Raise(NotifyEvent)` puts the event on a `Channel`; never throws.
  - `NotifyWorker` (`BackgroundService`): reads the channel, applies NOTIFY-05's grouping/debounce (timers through
    `TimeProvider`, so tests use `FakeTimeProvider`), quiet hours, and fans out to the enabled targets whose events
    include it, with retries.
  - `INotifySender` per kind: `DiscordSender`, `NtfySender`, `AppriseSender`, `WebhookSender`, each mapping
    title/body/level and using the named `HttpClient`s the *arr clients use (`ArrClientFactory.Verified` / `Unverified` by the SSL setting, no
    redirects).
- Event sources call `Notifier.Raise` (one line each): `Encoder` (failed job; lane idle → finished summary),
  `DailyDownloadLimit` (on reaching), `Auth` (failed sign-in, with the client address from `ClientAddress`),
  `HuntContext` (command failed/timed out), and a subscriber to `HealthChanged` for `app_offline`/`app_online`/
  `health_issue`.
- Endpoints: `GET/POST /api/notifications/targets`, `PUT/DELETE /api/notifications/targets/{id}` (secrets never
  returned; `has_url`, `has_token` instead), `POST /api/notifications/targets/{id}/test`, `GET /api/notifications/recent`.
- UI: Settings → Notifications tab: the target list, an edit form per target (kind picker shows the fields that kind
  needs, event checkboxes, quiet hours), Send test, last error, and the recent list.

## 5. Notes and risks

- **Apprise** needs the user's own Apprise API server (`caronc/apprise-api`); the help text links to it. Parsing
  Apprise URLs ourselves would mean reimplementing 100+ services.
- **Secrets in URLs:** Discord webhook and ntfy topic URLs are themselves secrets; treat the whole URL as one
  (NOTIFY-03). `Logging.Redact` (LOG-05) only masks API keys today: extend it to Discord webhook tokens
  (`/api/webhooks/{id}/{token}`) and never log a target URL at all.
- **Spam:** the debounce rules are deliberately conservative; every threshold is a constant except the offline delay.
  Measure after use before adding more settings.
- **SSRF:** targets are configured by the signed-in admin only; still http/https only and no redirects, like the
  *arr connections.
- **Restart:** pending grouped/held messages are in memory and lost on restart (logged at shutdown if any); acceptable
  for notifications.
- **Later:** per-instance event filters, a "daily digest" mode, email via SMTP directly.

- **N1 decisions.** The four kinds are one `NotifySenders.Request(target, message)` switch rather than an
  `INotifySender` per kind: each is a few lines of request building, and a pure function is easy to test. Apprise
  posts `{title, body, type}` to the URL given (the Apprise API's `/notify/{key}`), adding `urls` when the token field
  is set (`/notify` with Apprise URLs). `url` and `token` follow the API-key rule: absent or null keeps the stored
  value; `""` clears the token. `Notifier.Send` is one attempt (used by Send test, no retries); `Notifier.Raise` queues
  for `NotifyWorker`, which fans out per message on its own task so one slow target holds nothing up. Every attempt,
  failed or not, goes in the recent list (NOTIFY-11 lands in N1, its UI in N3); test sends too, with event `test`. A
  successful send clears the target's `last_error`. The quiet-hours columns exist but are unused until N3. Log
  redaction now masks Discord webhook tokens; target URLs are never logged.
- **N2 decisions.** The rules live in `Notify/NotifyRules.cs` (not the worker): sources call one method each
  (`EncodeFailed`, `EncodeFinished`, `DownloadLimitReached`, `HuntCommandFailed`, `SignInFailed`) and it subscribes
  to `HealthChanged`; `Notifier` only queues and sends. `public_url` and `notify_offline_minutes` (5–120, default 10)
  are general settings now; their fields come with the N3 UI. Because `HealthChanged` fires only on changes, a new
  issue is confirmed by a timer 6 minutes later (past the next scheduled check) that looks at `HealthMonitor.Current`:
  sent if a newer check still reports it and it isn't hidden; if no newer check has run yet it waits again (3 tries).
  Its clearing is sent only if it was. `encode_finished` is per encoder lane (audio, video): when a lane runs dry after
  encoding at least one file, with that run's counts and the space saved. A wrong two-factor code counts as a failed
  sign-in too. Tests cover grouping, sign-ins, outages and issue confirmation through the rules; the one-line calls
  in Encoder, DailyDownloadLimit, HuntContext and Auth are not exercised end to end.
- **N3 decisions.** Quiet hours are applied in `Notifier.Fan` per target: a message below `error` inside the window is
  held; the first one held starts a timer to the window's end, which sends one `quiet_summary` (up to 10 titles with
  their times, highest level of those held), or the message itself when only one was held; nothing if the target was
  removed or turned off meanwhile. Windows use the server's local time and may cross midnight; start and end are set
  together or not at all. The Notifications tab holds the target cards (each its own form, outside the settings
  form), the recent list (refreshed every 15 s and after Send test) and an "All targets" fieldset with Public URL and
  Offline delay, saved with the page's Save. The token can be removed with a checkbox (sends `token: ""`). The
  `notify_offline_minutes` migration gives existing installs 10, not 0. Checked in the browser: add a webhook target,
  URL kept write-only, Send test shows the sanitised error.

## 6. Delivery phases

| Phase | Scope | Status |
|-------|-------|--------|
| N1 | Table + migration, target endpoints (secrets write-only), `Notifier`/`NotifyWorker` with retries, the four senders, Send test; tests with a fake HTTP handler per kind | done |
| N2 | Event sources wired: encode failed/finished, download limit, sign-in failures, hunt command failed, health (`HealthChanged`); debounce and grouping (NOTIFY-05) with `FakeTimeProvider` tests | done |
| N3 | UI: Settings → Notifications (targets, events, test, last error, recent list), `public_url` and offline-delay settings; quiet hours | done |
| N4 | README, SPEC §26 (and D-8, §2.2); the manual check against a real Discord webhook and ntfy topic was skipped at the user's request | done |

### Test plan (minimum)

- Each sender's request (URL, headers, body) for each level; secrets absent from logs and API answers.
- Retries: fail, fail, succeed → one message; four failures → logged, `LastError` set, no notification about it.
- Grouping: 3 encode failures within 2 min → one message; offline < delay → nothing; offline ≥ delay then back →
  two messages; a health blip cleared before the next check → nothing.
- Quiet hours hold warnings and send one summary at the end; errors go through.
- Sign-in: 4 failures → nothing; 5th → one message; more within the hour → nothing.
