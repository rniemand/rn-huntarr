# Installation

[← Back to the README](../../README.md)

The [quick start](../../README.md#quick-start) is enough to run RnHuntarr. This page covers the rest: folders, variables,
graphics cards, reverse proxies, updates and backups.

## Folders

Only `/config` is required. The others switch on features, so add them when you want them.

| Mount | Needed for | Access |
|---|---|---|
| `/config` | Everything: database, settings, logs. | read-write |
| `/music` | [Playing music](music.md) and [encoding it](encoding.md). | `:ro` to play, read-write to encode |
| `/tv`, `/movies` | [Watching and downloading](video.md), [encoding video](encoding.md), [missing subtitles](library.md#missing-subtitles). | `:ro`, or read-write to save or delete subtitles and audio |
| `/backup` | Keeping the originals of encoded music. | read-write |
| `/video` | Encoded episodes and movies. | read-write |

**Use the same paths as Sonarr, Radarr and Lidarr.** If Lidarr sees `/music/Artist/Album/01.flac`, mount that folder at
`/music` here too. When Sonarr or Radarr uses another path, set it under **Settings → Encoding → Sonarr · TV** or
**Radarr · movies**: *Sonarr's folder* is the path Sonarr sees (say `/media/tv`), *Same folder in RnHuntarr* is where it is
mounted here (`/tv`). This applies to watching and subtitles too, not only encoding.

A compose file with everything:

```yaml
services:
  rn-huntarr:
    image: niemandr/rn-huntarr:latest
    container_name: rn-huntarr
    ports:
      - "9705:9705"
    volumes:
      - ./config:/config
      - /path/to/music:/music
      - /path/to/tv:/tv
      - /path/to/movies:/movies
      - /path/to/backup:/backup
      - /path/to/encoded:/video
    environment:
      - TZ=Europe/London
      - PUID=1000
      - PGID=1000
    restart: unless-stopped
```

## Variables

| Variable | Default | What it does |
|---|---|---|
| `TZ` | `UTC` | Time zone for logs, hourly caps, schedules and the daily download limit. |
| `PUID` / `PGID` | `1000` | User and group RnHuntarr runs as. They own `./config`, and need write access to any folder it writes to. Never root. |
| `PORT` | `9705` | Port the app listens on inside the container. |
| `BACKUP_DIR` | `/backup` | Where originals are kept before encoding music. |
| `VIDEO_DIR` | `/video` | Where encoded episodes and movies go, in its `tv` and `movies` folders. |
| `DB_ENGINE`, `DB_CONNECTION_STRING` | SQLite | Use [MariaDB](mariadb.md) instead of the built-in database. |
| `RESET_AUTH` | off | `true` runs the account setup again; see [a lost password](accounts.md#a-lost-password-or-phone). |

On Unraid, use `PUID=99` and `PGID=100`. Instead of `PUID`/`PGID` you can use Docker's `user: "1000:1000"`, as long as
`./config` is already writable by that user. The image has a `/ping` health check.

## Graphics card

Optional. A graphics card speeds up [encoding video](encoding.md#video) and converting what you [watch](video.md).

- **NVIDIA:** install the NVIDIA Container Toolkit on the host and add `runtime: nvidia` with
  `NVIDIA_VISIBLE_DEVICES=all` (on Unraid, `--runtime=nvidia`). The image already sets `NVIDIA_DRIVER_CAPABILITIES`.
- **Intel Quick Sync** (amd64 images): pass the device with `devices: ["/dev/dri:/dev/dri"]`. No `group_add` is needed.

## Reverse proxy

- Use HTTPS if RnHuntarr can be reached from outside your home.
- Enter the proxy's address under **Settings → Security → Trusted proxy IPs/CIDRs**. Without that, all visitors look like
  one, and share one limit of five sign-in attempts a minute.
- Allow answers to take 40 seconds: jumping ahead in a video can wait for the conversion.

## Updating and backups

```sh
docker compose pull && docker compose up -d
```

Database changes are applied on start, and an older version can't read a newer database. RnHuntarr therefore
saves a backup in `./config/backups` first, as `before-update-to-….zip`, and keeps the last 3. To go back, [restore it by hand](#restoring-by-hand)
with the older version. You can also make a backup yourself: **Settings → General → Download backup**. It holds your apps' API keys and passwords, so keep it private.

For automatic backups, press **RnHuntarr isn't backed up** on Home and then **Back up every night**, or add a schedule with **Back up RnHuntarr** in **Configuration → Scheduling**. They are saved in
`./config/backups`, and the last 7 are kept; change that under **Settings → General → Backup**.

To survive a broken disk, copy them to a second one, such as a NAS: mount a folder into the container that RnHuntarr can write to,
for example `- /mnt/nas/rn-huntarr:/backups`, and enter `/backups` as **Second folder** there. If RnHuntarr
isn't running at that time, it makes one backup when it starts again. The page's History tab shows whether each one worked. To be told when one
fails, tick **Backup or schedule failed** on a [notification target](dashboard.md#notifications).

To restore a saved one, pick it under **Settings → General → Saved backups**, where you can also download or delete it. For a file from
elsewhere, or on a new install, use **Restore backup** there. Restoring replaces all of RnHuntarr's data, so
you may have to sign in with the backup's password. RnHuntarr stops to do it, and Docker starts it again with the
`restart: unless-stopped` line above; without a restart policy, start it yourself. Your current data is first saved in
`./config/backups` as `before-restore-….zip`. Those aren't deleted automatically; delete the ones you don't need under Saved backups. A backup from a newer version is refused: update first.

### Restoring by hand

If RnHuntarr doesn't start, or to go back to an older version:

1. Stop the container.
2. Move everything out of `./config` (keep the backups), including `rn-huntarr.db-wal` and `rn-huntarr.db-shm` if they are there. Left behind, those
   two would damage the restored database.
3. Unzip the backup into `./config`.
4. Start the version the backup was made with (its number is in the file's name) or a newer one.

With MariaDB, the steps by hand are in [its guide](mariadb.md#backups).

After an update, everybody sees once **What’s new** for them, above the page. It stays under **Account → What’s new**.

## Running from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js 22](https://nodejs.org).

```sh
cd ui && npm ci && npm run build && cd ..   # builds the UI into src/RnHuntarr/wwwroot
dotnet run --project src/RnHuntarr          # API and UI on http://localhost:9705
```

For UI work with hot reload, keep the app running, run `npm run dev` in `ui/` and open <http://localhost:5173> (it proxies
`/api` to the app). To build the Docker image yourself, use the repository's [`docker-compose.yml`](../../docker-compose.yml)
(`build: .`). Encoding and playing need ffmpeg, HandBrakeCLI and mkvmerge (MKVToolNix), which the Docker image includes; elsewhere they are taken
from the `PATH`, or from `FFMPEG_PATH`, `FFPROBE_PATH`, `HANDBRAKE_PATH` and `MKVMERGE_PATH`.
