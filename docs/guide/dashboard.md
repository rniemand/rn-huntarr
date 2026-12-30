# Dashboard and monitoring

[← Back to the README](../../README.md)

## Home

Home shows one app at a time, under a row of tiles with each app's status and how much is missing or can be upgraded.

![Home](../images/home.png)

For **Sonarr, Radarr and Lidarr**:

- Number tiles for hunted, upgrade searches, wanted, upgrades, upcoming and queued. Click one to see what it counts.
  Hunted and Upgrade searches also say how many of the last 30 days' searches ended in an import.
- How much of the hourly search cap is used, when the next cycle runs, and what the last one did.
- Free space on the disks of its root folders, with a [warning when it runs low](settings.md), and after a week when it will be full at this pace.
- Buttons to open the app, run a cycle now, pause, start an [import](hunting.md#importing-a-folder) or reset the counters. Once paused, choose
  whether hunting goes on by itself after 1, 3, 8 or 24 hours.
- Tabs:

| Tab | Shows |
|---|---|
| Queue | The app's downloads, why an import is stuck, and a way to fix or delete them. Deleting can also block a bad release and have the app find another; tick several to do them together. A release's name opens it in your library. The progress of SABnzbd downloads is live. |
| History | What was searched, and [what came of it](hunting.md#history). |
| Missing, Upgrades | Everything the hunt will get to. Search, pick a release, [don't search or ignore](hunting.md#doing-it-by-hand); tick several to do them together. Both show how often each was searched, and when it is next ("Off" if that hunt is set to 0 a cycle). |
| Discover | [Suggestions](library.md#discover-and-add) based on your library. |
| Search | [Find and add](library.md#discover-and-add) something new. |
| Blocked | Releases the app won't download again, with **Unblock** for when you change your mind. |
| Logs | The app's own log, live. |

When a download finished but wasn't imported, press **Fix import** beside it in the Queue tab. You see its files, what the app takes
each for and why it wouldn't import them. Tick the ones you want; if the match is wrong or missing, choose the right show, episodes,
movie or album from your library, or the right quality. Then press **Import**. In Lidarr you choose the album, and Lidarr matches the tracks.

[SABnzbd, Prowlarr and Profilarr](downloads.md) have their own tiles once connected. With more than one app, **All downloads** has every
queue in one list. The last tile, **History**, lists the
[searches of every app](hunting.md#history). With several instances of an app, Home
shows the one marked **primary** on the app's page; pick another by its name at the top of the card.

When something is wrong, a **Needs attention** row at the top links to it: an app that's offline, a health warning, a failed
download, a failed encode, or RnHuntarr itself not being [backed up](installation.md#updating-and-backups). On a phone, several are folded into one line; tap it to see them.

## Health

Every 5 minutes RnHuntarr asks each app for its own problems, such as a failing indexer or a missing root folder. They show
as a badge on the app's card and a dot in the side panel, with help links. Hide the ones you don't care about. Notices such
as "a new version is available" are left out unless you turn them on in Settings → General.

## In another dashboard

Homepage, Home Assistant and the like can show RnHuntarr's numbers. Make a key under **Settings → Security → Key for other dashboards** and
have them read `/api/summary` with it in the `X-Api-Key` header. For Homepage:

```yaml
widget:
  type: customapi
  url: http://rn-huntarr:9705/api/summary
  headers:
    X-Api-Key: your-key
  mappings:
    - { field: missing, label: Missing, format: number }
    - { field: queue, label: Queued, format: number }
    - { field: problems, label: Problems, format: number }
```

## From a script

To read more than those numbers, or to pause and start hunting, make a key under **Settings → Security → API keys** and send it in the
same header. A key can only read, unless you tick **May also pause, resume and start hunting**. Settings, accounts and backups stay closed to it.

```sh
curl -H "X-Api-Key: your-key" http://rn-huntarr:9705/api/status
curl -H "X-Api-Key: your-key" -X POST "http://rn-huntarr:9705/api/hunting/pause?hours=3"
```

`/api/openapi.json` describes every address and names those a key opens. Remove a key to stop it at once.

The key can only read these counts. They are read again at most once a minute.

## Notifications

**Settings → Notifications** sends to up to 5 places:

- **Discord**, **ntfy**, any **Webhook** (JSON), or **Apprise**, which reaches Telegram, Pushover, Slack, email and 100+
  more through your own Apprise API server.

Each picks what it hears about: new episodes and movies, items that keep failing, encodes failed or finished, the daily download limit, an app down for a while, new health
issues, scheduled backups and other schedules that fail, problems users report, and repeated failed sign-ins. Failures are grouped, sending is retried, and optional **quiet hours** hold all but
errors. Set **Public URL** to have messages link back to RnHuntarr.

- **Ready to watch** says when new episodes or movies have arrived. A season is one message, sent a few minutes after
  its last episode. Replacing a file with a better one doesn't count as new.
- **New this week** lists the last 7 days' new episodes and movies once a week, on Fridays at 17:00 unless you pick
  another day and hour under **All targets**. It ends with what the hunts did: how many searches, how many led to an
  import, and which downloads failed. With nothing new and nothing searched, there is no message. It's off until you tick it.

- **Keeps failing** names an episode, movie or album once three downloads of it in a row have failed, so you can pick another
  release by hand. You hear about it once, until it is imported.

Targets you already had get none of these until you tick them. If Sonarr or Radarr already send you "imported" messages
(their Settings → Connect), turn those off or leave **Ready to watch** unticked, or you'll hear everything twice.

## Logs

**Configuration → Logs** shows live logs for RnHuntarr and for each app's hunting. Filter by app, instance, level or text, pause, copy or
download them. Turn on *Enable verbose logging* in Settings → General for more detail. API keys are never logged.
**Load earlier** goes back further, and **Download full log** saves all of it as a zip. When Sonarr, Radarr or Lidarr refuses a request, the log says which one and what was answered.

## Performance

A small meter in the side panel shows CPU and memory, and progress while something encodes. Click it for live charts of the
last minute, for the whole machine, RnHuntarr itself, the encoder and, if you like, every CPU core. On anything but Linux or
Docker, only RnHuntarr and the encoder are shown.

## Getting around

- **Search** (`/` or `Ctrl+Space`) finds shows, episodes, movies, artists, albums, songs, lists, playlists, settings and pages, and
  plays what is downloaded. When it finds nothing, it offers to look it up and add it, or to ask for it with a user account. Accents, punctuation and spaces don't matter: `spiderman` finds Spider-Man.
- **Shortcuts:** `G` then `H`, `M`, `J`, `Y`, `L` or `S` goes to Home, My Songs, Jobs, History, Logs or Settings. `?`
  lists them all while a song is loaded.
- **Theme:** dark, light or following your device. The button is at the bottom of the side panel.
- **Your choices follow you:** sorts, filters, page sizes and the like are kept with your account, in every browser.
- **On a phone,** everything works by touch.

<img src="../images/mobile.png" alt="Home on a phone" width="300">
