# General settings

[← Back to the README](../../README.md)

Everything is configured in the browser; there are no config files to edit. Use **Find a setting** at the top of the Settings page to jump
to one. Settings for a feature are on its own page:

[Hunting](hunting.md#settings-for-each-instance) · [Encoding](encoding.md) · [Notifications](dashboard.md#notifications) ·
[Sign-in](accounts.md) · [Docker variables](installation.md#variables)

| Setting | Default | What it does |
|---|---|---|
| Search an item again after | `168` hours | How long an item is left alone after it was searched. [Up to 8 times longer](hunting.md#limits) if searches keep finding nothing. |
| Daily download limit | `0` GB (off) | Stop hunting for the day once SABnzbd has downloaded this much. |
| Max download queue | `-1` (off) | Used by instances that don't set their own. |
| Keep history for | `90` days | How long the search history is kept. |
| API timeout | `120` seconds | How long to wait for an app to answer. |
| Command check interval, attempts | `1` second, `600` | How often, and how many times, to ask an app whether a search has finished. |
| Verify SSL certificates | on | Turn off for apps with self-signed certificates. |
| Trusted proxy IPs/CIDRs | empty | [Reverse proxies](installation.md#reverse-proxy) allowed to pass on a visitor's real address. |
| Enable verbose logging | off | More detailed logs, at once. |
| Show notices in health | off | Also list the apps' notices, such as "a new version is available". |
| Low disk space | `50` GB | Warn when the disk of a Sonarr, Radarr or Lidarr root folder has less than this free, and stop [hunting](hunting.md#limits) while all its root folders do. `0` turns it off. |
| Pictures on the seek bar | off | Show a picture of the place under the pointer in the [video player](video.md#the-player). |
| Make them for every video beforehand | off | Makes those pictures in the background, so they show at once. Takes days for a big library, and some 3 MB a film. |
| Check for new versions | on | Ask Docker Hub once a day whether a newer RnHuntarr is out, and say so at the bottom of the side panel, with what changed (from GitHub). |
| Public URL | empty | The address you open RnHuntarr at, so notifications can link back. |
| Offline delay | `10` minutes | How long an app must be down before a notification says so. |
| New this week: day, hour | Friday, `17:00` | When the weekly [notification](dashboard.md#notifications) of new episodes and movies is sent. |
| TMDB API key | empty | [Show suggestions](library.md#discover-and-add) (Discover tab). |
| OpenSubtitles.com account | empty | [Subtitles for movies](library.md#missing-subtitles) (Subtitles tab). |

**Clear library cache** (General) forgets what RnHuntarr remembers of your libraries, so every page asks the apps afresh. Library pages also have
their own reload button.

## Refresh intervals

Each app's page has a **Refresh** tab for how often its data is reloaded while it's on screen.

| App | Defaults |
|---|---|
| Sonarr, Radarr, Lidarr | status 30 s, library counts 60 s, download queue 30 s |
| SABnzbd | queue 3 s, download totals 15 s, history 30 s |
| Prowlarr | status 30 s, sent list 30 s |
| Profilarr | status 30 s |
