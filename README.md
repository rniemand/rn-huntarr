# RnHuntarr

> [!IMPORTANT]
> 🤖 **This project is 100% AI vibecoded.** Every line of code, test and doc was written by
> [Claude](https://claude.com/claude-code) (Anthropic), steered by a human. Review it like you would any other
> third-party code before trusting it with your media library.

[![CI](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml/badge.svg)](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml)
[![Docker Hub](https://img.shields.io/docker/pulls/niemandr/rn-huntarr?logo=docker&label=docker%20pulls)](https://hub.docker.com/repository/docker/niemandr/rn-huntarr)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

RnHuntarr keeps Sonarr, Radarr and Lidarr searching for **missing** and **upgradable** media, a little at a time, so
your indexers don't get hammered. It also puts your SABnzbd queue, Prowlarr search and Profilarr sync status on one
dashboard. It runs as a single small Docker container.

![Home dashboard](docs/images/home.png)

## Contents

- [Quick start](#quick-start) (5 minutes)
- [First run](#first-run)
- [Features](#features)
- [Configuration](#configuration)
- [Updating and backups](#updating-and-backups)
- [Running from source](#running-from-source)

## Quick start

1. Save this as `docker-compose.yml`:

   ```yaml
   services:
     rn-huntarr:
       image: niemandr/rn-huntarr:latest
       container_name: rn-huntarr
       ports:
         - "9705:9705"
       volumes:
         - ./config:/config
         # - /path/to/music:/music:ro   # optional: play Lidarr tracks; mount it at the path Lidarr uses
         #                              # (drop :ro to re-encode tracks, see Encoding below)
         # - /path/to/backup:/backup    # optional: originals kept before encoding, when backups are on
         # - /path/to/tv:/tv:ro         # optional: Sonarr's and Radarr's folders (other paths: see Video encoding),
         # - /path/to/movies:/movies:ro #   to watch, download and encode episodes and movies (see Video encoding);
         #                              # drop :ro to fetch missing subtitles
         # - /path/to/encoded:/video    # optional: where encoded episodes and movies go (tv/ and movies/ inside)
       environment:
         - TZ=Europe/London   # your time zone: logs, hourly caps and schedules use it
         - PUID=1000          # owner of ./config; the app never runs as root
         - PGID=1000
       restart: unless-stopped
   ```

2. Start it:

   ```sh
   docker compose up -d
   ```

3. Open <http://localhost:9705> (or `http://<your-server>:9705`) and follow [First run](#first-run).

Everything RnHuntarr stores (database, settings, logs) lives in `./config`.

To play Lidarr tracks on an album's page, RnHuntarr needs to read your music files. Mount the music folder read-only,
at the same path Lidarr's container uses for it: if Lidarr sees `/music/Artist/Album/01.flac`, mount it at `/music`.
To [re-encode tracks](#encoding), mount it read-write instead.

## First run

**1. Create your account.** The setup page asks for a user name and password, then who has to sign in:

| Sign-in mode | Use it when |
|---|---|
| **Login** (recommended) | Everyone signs in. Needed for [more than one account](#accounts-for-other-people). |
| **Local bypass** | No sign-in from your home network; anyone else signs in. |
| **No login** | RnHuntarr sits behind a reverse proxy that does its own sign-in (Authelia, Authentik, …). |

You can then turn on two-factor sign-in with any authenticator app, or skip it and do it later on the **User** page.

**2. Connect your apps.** Each app has its own page under **Apps** in the sidebar. Enter the URL and API key, press
**Test connection**, then **Save**. The connection test uses the URL as RnHuntarr's container sees it, so use the
host name or IP your other containers use, not `localhost`.

| App | URL example | Where to find the API key |
|---|---|---|
| Sonarr | `http://sonarr:8989` | Sonarr → Settings → General → Security |
| Radarr | `http://radarr:7878` | Radarr → Settings → General → Security |
| Lidarr | `http://lidarr:8686` | Lidarr → Settings → General → Security |
| SABnzbd | `http://sabnzbd:8080` | SABnzbd → Config → General → Security |
| Prowlarr | `http://prowlarr:9696` | Prowlarr → Settings → General → Security |
| Profilarr (v2) | `http://profilarr:6868` | Profilarr → Settings → Security (read access to System is enough) |

Every app is optional: add only the ones you run. If you use a URL base (e.g. `/sonarr`), include it in the URL.

**3. Done.** Hunting starts straight away with gentle defaults: one missing item per instance every 15 minutes, and
at most 20 searches an hour. Watch it on **Home**, and raise the numbers once you're happy
(see [Configuration](#configuration)).

![Sonarr instance settings](docs/images/sonarr.png)

## Features

**Hunting (Sonarr, Radarr, Lidarr)**

- Searches missing and below-cutoff items a few at a time, with a wait between cycles, an hourly search cap and an
  optional download-queue limit, per instance.
- Doesn't search the same item again for a set time (a week by default).
- Searches Sonarr by episode, season pack or whole show; Radarr by physical, digital or cinema release; Lidarr by
  album or artist.
- Skips monitored-only and unreleased items if you want it to (both on by default).
- Up to 9 instances of each app, each with its own settings.

**Dashboard**

- One card per app showing connection status, next cycle, hunt counters, hourly-cap use and library counts (missing,
  upgrades, upcoming, queued).
- Each card has tabs for history, missing, upgrades and the app's own logs. You can search, ignore or open any item
  from there.
- See each app's download queue, with the reason when an import is stuck, and delete items from it.
- Quick buttons to open the app, its release calendar or library, run a cycle now, pause, or start an import.
- Reorder and collapse the cards; your layout is remembered in the browser.
- Works on phones: the layout reflows and long button rows scroll sideways.

**Downloads**

- **SABnzbd:** shows the live queue, a filterable history and download totals. Pause or resume the queue or one
  item.
- **Daily download limit:** on a capped connection, hunting stops for the day once SABnzbd has downloaded a set
  number of GB.
- **Automatic import:** give an instance an import folder and its card gets a button that asks the app to scan and
  import it. The folder can be typed or picked from SABnzbd's categories.

**Prowlarr search**

- Search your indexers by text, category or indexer, then send a result straight to SABnzbd.
- Releases you've already sent are marked, so you don't download the same thing twice. Recent searches and sent
  releases each have their own tab.

![Prowlarr search](docs/images/prowlarr.png)

**Encoding**

- Re-encode lossless track files (FLAC, ALAC, WAV, AIFF, APE, WavPack) to FLAC, MP3, AAC, Opus or Ogg Vorbis with
  ffmpeg (included in the image), from an album's page or automatically as Lidarr imports new tracks.
- Optionally keeps each original in a backup folder, so an album or a single file can be restored.
- Encode Sonarr episodes and Radarr movies with HandBrake to a separate folder, leaving the originals untouched.
- An Encoder page shows the queue, with pause, resume, cancel and reordering, and the file encoding now with its
  progress and time left; a History tab with the finished files; and a Reporting tab with the space saved by
  encoding music. See [Encoding](#encoding).

**Music player**

- Play your downloaded Lidarr music in the browser: an album, an artist, a shuffle of random songs or your liked
  songs. The player stays at the top of every page while you browse (on phones, a mini player at the bottom that opens
  into a full card with large cover art), keeps its queue and volume across reloads and works with your keyboard's
  media keys.
- Pick songs by genre, artist or maximum length, from the player or the Lidarr library page.
- Lyrics that follow along with the song, found on [LRCLIB](https://lrclib.net) (free, no key) and kept in RnHuntarr.
  View, add, edit or delete them per song on a Lidarr album's page.
- Continuous play keeps adding random songs so the music never runs out. Save and load queues.
- Close the player (×) to stop the music and clear the queue; it comes back when you play something.

**Video player**

- Play downloaded Sonarr episodes and Radarr movies in the browser, on a computer or phone. Files the browser can't play
  are converted while you watch, so you can jump to any point at once.
- Carries on where you left off, on any device you sign in on. The next episode starts by itself, and the show page has a
  **Continue** button. **Skip intro**, **Skip recap** and, at the end credits,
  **Next episode** show when the file has chapters with such names.
- Pick the audio track, and subtitles from inside the file or beside it; your languages are remembered. See [Watching](#watching-sonarr-radarr).

**My Media**

- A Plex-style place to pick something and play it: what you were watching, what's new, and all your downloaded movies and
  shows as posters, with search, sorting and filters.
- **Music:** every artist with something downloaded, with their albums and songs to play or download.
- A page for each movie and show, with seasons and a picture from each episode's own file.
- Keep a **My List** for later, and mark a movie, episode, season or whole show as watched.

![My Media](docs/images/media.jpg)

**Everything else**

- **Library browser:** browse your shows, films and artists, and view each app's release calendar. A movie's page
  lists its file and any encoded copy in a table (quality, resolution, codecs, size), each with download and delete.
  Sonarr's Encoded tab lists every encoded episode as a tree of shows and seasons, also with download and delete.
  Pages open at once from RnHuntarr's own cache of what each app last said, then check for changes; your own actions
  and new imports show up straight away, and if an app is down you still see its last data, with a notice.
- **Missing subtitles:** the Missing Subs tab of a Sonarr or Radarr library lists the files with no subtitles in your
  language, embedded or beside the video, and fetches them one by one or all at once. TV subtitles come from
  [Gestdown](https://www.gestdown.info) (free, no key); movies, and TV it doesn't have, from
  [OpenSubtitles.com](https://www.opensubtitles.com) with a free account (Settings → Subtitles), which limits downloads
  per day. They're saved as `Name.en.srt` beside the video, where Plex and VLC find them, so mount `/tv` and `/movies`
  read-write.
- **Scheduling:** pause, resume or change the API limit at set times, for everything, one app or one instance.
- **History and logs:** a searchable record of every item searched, and live, filterable logs.
- **System load:** a small meter in the sidebar shows the server's CPU and memory use (and the encoder's while it
  runs); click it for a Task Manager-style Performance page with live charts of the last minute. CPU and memory
  are the whole machine's on Linux/Docker; elsewhere only RnHuntarr and the encoder are shown.
- **Health:** each app's own problems (a failing indexer, a missing root folder, SABnzbd warnings) show as a badge on
  its card, with the full list and help links one click away, and a dot in the sidebar. Any issue can be hidden.
- **Notifications:** Settings → **Notifications** sends to up to 5 targets: **Discord**, **ntfy**, **Apprise**
  (Telegram, Pushover, Slack, email and 100+ more through your own Apprise API server) or any **Webhook** (JSON).
  Each picks its events: encodes failed or finished, the daily download limit reached, an app down for a while or a
  new health issue, and repeated failed sign-ins. Failures are grouped, sends are retried, and optional quiet hours
  hold all but errors until they end. "Downloaded" and "imported" messages are left to the apps' own
  Settings → Connect.
- **Profilarr:** shows which quality profiles are synced to which app, and when.
- **Accounts for others:** give family or friends a sign-in of their own that can play and download your music, shows and
  movies, and nothing else. See [Accounts for other people](#accounts-for-other-people).
- **Secure by default:** everyone signs in, with optional two-factor. API keys are stored but never sent back
  to the browser.

| History | On a phone |
|---|---|
| ![History](docs/images/history.png) | <img src="docs/images/mobile.png" alt="Home on a phone" width="300"> |

## Configuration

Everything is configured in the UI and saved in `./config`; there are no config files to edit.

### Docker

| Variable | Default | What it does |
|---|---|---|
| `TZ` | `UTC` | Time zone for logs, hourly caps, schedules and the daily download limit. |
| `PUID` / `PGID` | `1000` | User and group that own `./config`. The app never runs as root. |
| `PORT` | `9705` | Port the app listens on inside the container. |
| `BACKUP_DIR` | `/backup` | Where originals are kept before encoding, when backups are on. Mount a folder there. |
| `VIDEO_DIR` | `/video` | Where encoded Sonarr and Radarr files go, in its `tv` and `movies` folders. Mount a folder there. |

Instead of `PUID`/`PGID` you can use Docker's `user: "1000:1000"`, as long as `./config` is already writable by
that user. The image has a `/ping` health check.

### Using MariaDB

RnHuntarr keeps its data in an SQLite file, `./config/rn-huntarr.db`, unless you point it at a MariaDB server (10.11
and 11.4 are tested; MySQL is not). Two variables switch it over:

| Variable | Value |
|---|---|
| `DB_ENGINE` | `mariadb` (`sqlite`, the default, keeps the file) |
| `DB_CONNECTION_STRING` | e.g. `Server=mariadb;Port=3306;Database=rnhuntarr;User=rnhuntarr;Password=secret` |

Give RnHuntarr a database of its own. It creates the database itself if its user may; otherwise create it first,
with the binary collation RnHuntarr needs (names and paths compare case-sensitively, as in SQLite):

```sql
CREATE DATABASE rnhuntarr CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;
CREATE USER 'rnhuntarr'@'%' IDENTIFIED BY 'secret';
GRANT ALL PRIVILEGES ON rnhuntarr.* TO 'rnhuntarr'@'%';
```

On start, RnHuntarr waits up to a minute for the server, then sets up the tables. **The first time**, while the
MariaDB database is empty, it copies everything from `rn-huntarr.db` into it (settings, instances, your account,
history, the library cache), all or nothing, before it starts. From then on it uses only MariaDB. The log shows
`Using MariaDB …` and the Settings page's info line says `database MariaDB`.

- **The copy is one way.** `rn-huntarr.db` is left as it was, as a backup. Turning MariaDB off again goes back to
  that file, without anything that changed since. To copy the file over again later, drop and recreate the MariaDB
  database: a database that already holds RnHuntarr's data is never copied into.
- **If the copy fails**, nothing is kept in MariaDB, the log says which table and why, and RnHuntarr stops; the next
  start tries again. A large library cache row may need a bigger `max_allowed_packet` on the server (e.g.
  `--max-allowed-packet=64M`).
- **`./config` is still needed**: logs and the keys that keep you signed in live there.
- The password in `DB_CONNECTION_STRING` is never logged.

[`docker-compose.yml`](docker-compose.yml) has a commented-out MariaDB service to start from.

### Hunting, per instance (Sonarr, Radarr, Lidarr)

Each instance has these settings. **App defaults** holds the values new instances start with.

| Setting | Default | What it does |
|---|---|---|
| Missing per cycle | `1` | Missing items searched each cycle (0 turns missing searches off). |
| Upgrades per cycle | `0` | Below-cutoff items searched each cycle (0 turns upgrades off). |
| Seconds between cycles | `900` | Wait between cycles (60 s to 7 days). |
| Hourly search cap | `20` | Most search commands an hour; protects your indexers. |
| Max download queue | general setting | Skip a cycle while the download queue holds this many items (-1 = off). |
| Monitored only | on | Only search monitored items. |
| Skip future releases | on | Skip items that aren't released yet. |
| Missing / upgrade mode | per app | Sonarr: episodes, season packs or shows. Lidarr: album or artist. Radarr: which release date counts. |
| Import folder | empty | Folder the import button asks the app to scan, as the app sees it. Type it, or with a SABnzbd set up, pick a SABnzbd category to fill in its folder. |

### General (Settings page)

| Setting | Default | What it does |
|---|---|---|
| Search an item again after | `168` hours | How long an item is left alone after it was searched. |
| Daily download limit | `0` GB (off) | Stop hunting for the day once SABnzbd has downloaded this much. Resumes at midnight. |
| Max download queue | `-1` (off) | Default for instances that don't set their own. |
| Keep history for | `90` days | How long the search history is kept. |
| API timeout | `120` seconds | How long to wait for an app to answer. |
| Verify SSL certificates | on | Turn off for apps with self-signed certificates. |
| Trusted proxy IPs/CIDRs | empty | Reverse proxies allowed to pass on the real client address. |
| Enable verbose logging | off | More detailed logs, switched on live. |
| Show notices in health | off | Also list the apps' notices (such as "a new version is available") with their errors and warnings. |
| Public URL | empty | The address you open RnHuntarr at (Notifications tab). Messages link back to it; no link without it. |
| Offline delay | `10` minutes | How long an app must be unreachable before a notification says so (5–120, Notifications tab). |

**Clear library cache** (General tab) forgets the cached Sonarr, Radarr and Lidarr data, so every library page asks the
apps afresh. Library pages also have their own reload button.

### Encoding

Settings → **Encoding** re-encodes Lidarr track files. Everything is off until you turn it on.

| Setting | Default | What it does |
|---|---|---|
| Enable encoding | off | Allows encoding and shows the **Encoder** queue in the menu. |
| Format / Quality | MP3, VBR V0 | FLAC (level 8/5), MP3 (V0, 320/256/192 kbps), AAC .m4a (256/192 kbps), Opus (192/160/128 kbps) or Ogg Vorbis (q8/q7/q6). |
| Back up originals | off | Move each original to the backup folder instead of deleting it, so it can be restored. |
| Encode new tracks automatically | off | Every minute, queue the tracks Lidarr imported since the last check. Your existing library is not queued. |
| Parallel audio encoders | `1` | How many music files are encoded at the same time (1–8). Video encoding stays one at a time. |

What you need:

- **The music folder mounted read-write**, at the same path Lidarr uses (`/path/to/music:/music`, no `:ro`).
  RnHuntarr runs as `PUID`/`PGID`, so that user needs write access to the album folders: set them to the folders' owner
  (usually the same as Lidarr's; on Unraid `PUID=99`, `PGID=100`).
- **For backups, a backup folder** mounted at `/backup` (`/path/to/backup:/backup`). An original at
  `/music/Artist/Album/01.flac` is kept at `/backup/music/Artist/Album/01.flac`. Backups stay until you restore them
  (from the Encoder page, the album's **Restore** button or the original's row under each encoded track, which can also download it) or delete them yourself.
- **A Lidarr quality profile that accepts the new format.** If an album's profile wants FLAC and you encode it to MP3,
  Lidarr (and RnHuntarr's upgrade search) will treat the MP3 as below the cutoff and download the FLAC again.

How it works: only lossless files are encoded; lossy files and files already in the target format are skipped, so
nothing loses quality twice. Each file is encoded to a hidden temp file next to the original, and only once that worked
is the original moved to the backup (or deleted) and the new file put in its place. When an album is done, Lidarr is
asked to rescan its folder so it picks up the new files. Queue an album with the **Encode** button on its page.
Opus and Ogg files don't keep embedded cover art, and AAC (.m4a) files lose MusicBrainz ID tags (Lidarr then
matches them by name and track number).

#### Video encoding (Sonarr, Radarr)

Sonarr and Radarr files are encoded with [HandBrake](https://handbrake.fr/) (HandBrakeCLI, in the Docker image) to a
separate output folder. The originals are only read, never changed, and Sonarr and Radarr don't see the encoded copies.

| Setting | Default | What it does |
|---|---|---|
| Encode Sonarr episodes / Encode Radarr movies | off | Allows encoding that app's files and shows the **Encoder** queue in the menu. |
| Preset | Fast 1080p30 | One of HandBrake's built-in presets, set for each app. The list comes from the HandBrakeCLI in the image. |
| Keep every audio track | on | Encode all audio tracks, not only the first (HandBrake's presets keep one). |
| Keep subtitles | on | Keep every subtitle track, never burned in. MP4 can't hold Blu-ray (PGS) subtitles: use an MKV preset for those. |
| Keep only if smaller | on | Discard an encode that comes out no smaller than its original (marked Skipped, not queued again with that preset). |
| Encode new imports automatically | off | Per app: every minute, queue the files Sonarr or Radarr imported since the last check. Your existing library is not queued. |
| Sonarr's / Radarr's folder | empty | Per app: the folder as Sonarr or Radarr sees it, when RnHuntarr has it at another path. |
| Same folder in RnHuntarr | `/tv`, `/movies` | Per app: where that folder is mounted in RnHuntarr. |

What you need:

- **Sonarr's and Radarr's media folders mounted** (read-only is enough), e.g. `/path/to/tv:/tv:ro` and
  `/path/to/movies:/movies:ro`. If Sonarr sees its folder at another path (say `/media/tv`), set **Sonarr's folder** to
  `/media/tv` and **Same folder in RnHuntarr** to `/tv` under Settings → Encoding → Sonarr (the same for Radarr):
  `/media/tv/Show/Season 1/…` is then read from `/tv/Show/Season 1/…`. Leave it empty when both use the same path.
- **An output folder** mounted at `/video` (`/path/to/encoded:/video`), writable by `PUID`/`PGID`. Without it, nothing
  is queued. RnHuntarr makes `tv` and `movies` folders in it and mirrors each file's whole path there, so shows in
  different root folders or Sonarr instances never share a copy: `/tv/Show/Season 1/Show - S01E01.mkv` is encoded to
  `/video/tv/tv/Show/Season 1/Show - S01E01.mp4` (`.mkv` for HandBrake's Matroska and Production presets).

Queue an episode, a whole season (from the show page or the season page) or a movie with its **Encode** button. An
episode or movie with an encoded copy shows an **Encoded** badge, with buttons to download the original or the
encoded file and to delete the encoded copy. A movie's page shows both files in a table, with each one's quality,
resolution, codecs and size. To encode a file again, delete its encoded copy first.

On the **Encoder** page, the file encoding now shows its progress and an estimate of the time left. The queue and the
finished files are listed 10 to a page. Any waiting file can be held (skipped until you resume it) and the queue can be
reordered by dragging rows or with the move-to-top and move-to-bottom buttons. Holding the file that's encoding stops it; it starts
again from the beginning when resumed.

HandBrake runs at low priority (`nice`), so the server stays responsive, and a file isn't started without at least its
own size free in the video folder. A file already encoded in another format (after changing presets) isn't encoded
twice. Audio (Lidarr) and video (Sonarr, Radarr) encode side by side, so a long movie doesn't hold up your albums.

When Sonarr or Radarr upgrades, renames or deletes a file, its old copy stays in the video folder. **Settings → Encoding
→ Leftover copies** finds the copies whose original is gone and deletes them, with any folders that leaves empty.
Copies are never counted as leftovers while their media folder (`/tv`, `/movies`) isn't mounted. When Sonarr or Radarr
replaces a file (an upgrade), encoding it again is allowed, and once the new copy is made, the old copies in that folder
are deleted for you.

**Hardware encoding.** HandBrake's *Hardware* presets (NVENC, QSV) appear in the preset list once HandBrake finds that
GPU; without one they're hidden. Pass the GPU to the container:

- **NVIDIA:** install the NVIDIA Container Toolkit on the host and run the container with the NVIDIA runtime
  (`runtime: nvidia`, or on Unraid `--runtime=nvidia` with `NVIDIA_VISIBLE_DEVICES=all`). The image already sets
  `NVIDIA_DRIVER_CAPABILITIES`.
- **Intel Quick Sync** (amd64 images): pass the render device, `devices: ["/dev/dri:/dev/dri"]`. RnHuntarr keeps the
  device's group when it drops to `PUID`/`PGID`, so no `group_add` is needed.

#### Watching (Sonarr, Radarr)

The **Play** button on a season's or movie's page needs `/tv` and `/movies` mounted as above; read-only is enough, and
encoding doesn't have to be on.

- **What needs converting:** MP4, M4V and WebM files the browser can decode are sent as they are, and an encoded copy is
  used when the original can't be. An MKV with ordinary H.264 video up to 4K keeps its picture: only its
  sound is converted, which takes little CPU. So does one with HEVC, in a browser that plays HEVC; HDR needs a
  screen that shows it too, and Dolby Vision plays as the HDR10 picture most such files also
  have, or is converted. Everything else is converted to H.264, up to 1080p in stereo.
  The original of a 4K film can need 80 Mbit/s: on a slow connection pick 1080p, 720p or 480p in the player's
  Quality menu, which has the server convert any video while you watch.
- **CPU:** converting is heavy work, and 4K HDR the heaviest: a small NAS may not keep up. Encode the title first, with an
  MP4 preset, and the copy plays without converting. At most 3 videos are converted at once.
- **With a Docker CPU limit** (`cpus:`), a video converted while the Encoder runs can stutter: they share the limit, even
  though the Encoder runs at low priority. Hold the Encoder while you watch, or raise the limit.
- **GPU:** one passed to the container ([Hardware encoding](#video-encoding-sonarr-radarr), NVIDIA or Intel) is used by
  itself. It only does part of the work, so it helps less with 4K HDR.
- **Disk:** a converted video keeps about 3 minutes in the container's `/tmp`, some 200 MB each, deleted as you go.
  An MKV that keeps its picture can take more: up to about 1 GB for a Blu-ray copy.
- **Behind a reverse proxy,** allow answers to take 40 seconds: jumping to a new place can wait for the conversion.
- **Keys:** Space or K play and pause, ← → 10 seconds, ↑ ↓ volume, 0–9 jump to that tenth of the video, F full screen, M mute,
  A audio track, C subtitles, N and P next and previous
  episode, S stop, < and > speed, I picture in picture (not in Firefox, which has its own button). On a phone, double-tap the left or right side to skip 10 seconds.
- **Audio track:** any but the file's default one is converted while you watch, also in a file that otherwise plays as it is.
- **No subtitles?** Pick a language in the subtitles menu and choose **Find online**: it's fetched as in the Missing Subs tab, so
  `/tv` and `/movies` must be writable, and movies need the OpenSubtitles.com account.
- **Subtitles out of step:** shift them earlier or later at the bottom of the subtitles menu.

**My Media** makes a small picture of each episode the first time you see it, by reading a little of its file, which can wake a
sleeping disk. The pictures are kept in the config folder, some 30 KB each.

Blu-ray and DVD subtitles inside a file are pictures: choosing one converts the video to draw them in.

### Accounts for other people

With the **Login** sign-in mode, an admin adds people under **Configuration → Users**. Give each a name, a role and a first
password, which they must change when they first sign in.

| Role | Can |
|---|---|
| **User** | Play and download everything in My Media, fetch a missing subtitle while watching, and keep their own likes, playlists, ratings, watch progress and My List. No settings, no apps, no deleting. |
| **Admin** | Everything, like you. |

- **Everyone sees the whole library.** There is no limit by age rating or library.
- **A lost password or phone:** an admin resets the password or turns off two-factor on the Users page. For the first account,
  start the container once with `RESET_AUTH=true`, then take it out again: setup runs again, and all else is kept, other accounts too.
- **Removing someone** also deletes their likes, playlists and progress.
- **From outside your home,** put RnHuntarr behind a reverse proxy with HTTPS, and enter the proxy under **Trusted proxy IPs**.
  Without that, all visitors share one limit of five sign-in attempts a minute.
- **Shared by everyone:** three conversions at once, your upload speed, and the OpenSubtitles.com daily allowance.

### Refresh intervals

Each app page has a **Refresh** tab that sets how often the UI reloads that app's data while it's on screen.

| App | Defaults |
|---|---|
| Sonarr, Radarr, Lidarr | status 30 s, library counts 60 s, download queue 30 s |
| SABnzbd | queue 3 s, download totals 15 s, history 30 s |
| Prowlarr | status 30 s, sent list 30 s |
| Profilarr | status 30 s |

### Scheduling

The **Scheduling** page runs actions at set times: pause or resume hunting, or change the hourly cap. Each one
applies to everything, one app or one instance. Times use the container's `TZ`.

## Updating and backups

```sh
docker compose pull && docker compose up -d
```

Database changes are applied automatically on start, and older versions can't read a newer database: back up first if you may
want to go back. To back up, copy `./config` while the container is stopped
(with MariaDB, back up its database too, e.g. with `mariadb-dump`).

## Running from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js 22](https://nodejs.org).

```sh
cd ui && npm ci && npm run build && cd ..   # builds the UI into src/RnHuntarr/wwwroot
dotnet run --project src/RnHuntarr          # API and UI on http://localhost:9705
```

For UI work with hot reload, keep the app running, run `npm run dev` in `ui/` and open <http://localhost:5173>
(it proxies `/api` to the app). To build the Docker image yourself, use the repository's `docker-compose.yml`
(`build: .`).

## Contributing

Contributions are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers how the project is organised, how to build and
test it, and what a good pull request looks like.

## Acknowledgements

RnHuntarr follows the ideas of Huntarr and newtarr but contains no code from either: it was written from a
behaviour specification ([docs/SPEC.md](docs/SPEC.md)).

## License

[MIT](LICENSE). The MariaDB support uses Oracle's MySQL Connector for Entity Framework Core
(`MySql.EntityFrameworkCore`), licensed GPL-2.0 with the Universal FOSS Exception, which allows its use in MIT
projects.
