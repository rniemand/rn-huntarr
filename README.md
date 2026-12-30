# RnHuntarr

> [!IMPORTANT]
> 🤖 **This project is 100% AI vibecoded.** Every line of code, test and doc was written by
> [Claude](https://claude.com/claude-code) (Anthropic), steered by a human. Review it like you would any other
> third-party code before trusting it with your media library.

[![CI](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml/badge.svg)](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml)
[![Docker Hub](https://img.shields.io/docker/pulls/niemandr/rn-huntarr?logo=docker&label=docker%20pulls)](https://hub.docker.com/repository/docker/niemandr/rn-huntarr)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

RnHuntarr keeps Sonarr, Radarr and Lidarr searching for **missing** and **upgradable** media, a little at a time, so your
indexers don't get hammered. On top of that it's one dashboard for your downloads, and a place to play your music, shows
and movies. It runs in Docker, with a MariaDB database beside it, and everything is set up in the browser.

![Home](docs/images/home.png)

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
         - ./config:/config   # keys, backups and logs
       environment:
         - TZ=Europe/London   # your time zone
         - PUID=1000          # owner of ./config
         - PGID=1000
         - DB_CONNECTION_STRING=Server=mariadb;Database=rnhuntarr;User=rnhuntarr;Password=change-me
       depends_on:
         - mariadb
       restart: unless-stopped

     mariadb:
       image: mariadb:11.4
       container_name: rn-huntarr-mariadb
       command: --character-set-server=utf8mb4 --collation-server=utf8mb4_bin
       volumes:
         - ./mariadb:/var/lib/mysql
       environment:
         - MARIADB_RANDOM_ROOT_PASSWORD=1
         - MARIADB_DATABASE=rnhuntarr
         - MARIADB_USER=rnhuntarr
         - MARIADB_PASSWORD=change-me   # the same as above
       restart: unless-stopped
   ```

2. Change `change-me` to a password of your own (letters and digits), the same in both places. Only RnHuntarr uses it, for its database.
   (Already have a MariaDB server? [Use that one](docs/guide/mariadb.md#using-your-own-server).) Then start it:

   ```sh
   docker compose up -d
   ```

3. Open <http://localhost:9705> (or `http://<your-server>:9705`) and create your account. Keep the sign-in mode on
   **Login** if you're not sure.

4. Connect your apps, under **Apps** in the side panel: enter the URL and API key, press **Test connection**, then **Save**.
   Add only the apps you use; the others then move behind **Connect more apps**.

That's it. Hunting starts by itself, gently: one missing item every 15 minutes for each app, and at most 20 searches an hour. Watch
it on **Home**, and [raise the numbers](docs/guide/hunting.md#settings-for-each-instance) once you're happy.

<details>
<summary><b>Where to find each app's URL and API key</b></summary>

| App | URL example | Where to find the API key |
|---|---|---|
| Sonarr | `http://sonarr:8989` | Sonarr → Settings → General → Security |
| Radarr | `http://radarr:7878` | Radarr → Settings → General → Security |
| Lidarr | `http://lidarr:8686` | Lidarr → Settings → General → Security |
| SABnzbd | `http://sabnzbd:8080` | SABnzbd → Config → General → Security |
| Prowlarr | `http://prowlarr:9696` | Prowlarr → Settings → General → Security |
| Profilarr (v2) | `http://profilarr:6868` | Profilarr → Settings → Security (read access to System is enough) |
| Plex | `http://plex:32400` | The server owner's token: [how to find it](docs/guide/video.md#plex) |

Use the host name or IP address your other containers use, not `localhost`. If an app has a URL base (e.g. `/sonarr`), include
it.

</details>

## What it can do

Start with hunting; the rest is there when you want it. Each page explains one part and its settings.

| | |
|---|---|
| 🎯 **[Hunting](docs/guide/hunting.md)** | Search for missing and better versions, with limits and schedules. |
| 📊 **[Dashboard](docs/guide/dashboard.md)** | Every app at a glance, with health warnings, notifications and logs. |
| 📚 **[Library](docs/guide/library.md)** | Browse and manage shows, movies and music. Calendars, new things to add, missing subtitles. |
| ⬇️ **[Downloads](docs/guide/downloads.md)** | SABnzbd's queue, Prowlarr search and Profilarr's sync status. |
| 🎵 **[Music player](docs/guide/music.md)** | Play your Lidarr music, with playlists, radio and lyrics. |
| 🎬 **[My Media](docs/guide/video.md)** | Watch your shows and movies in the browser, with subtitles, and carry on where you left off. Syncs with what you watched in Plex. |
| 🗜️ **[Encoding](docs/guide/encoding.md)** | Shrink music and video, or make copies for other devices. |
| 👥 **[Accounts and security](docs/guide/accounts.md)** | Sign-in modes, two-factor, and accounts for family and friends. |

Playing, encoding and subtitles need your [media folders mounted](docs/guide/installation.md#folders).

**Setting it up further:** [Installation](docs/guide/installation.md) (folders, variables, graphics cards, reverse proxies, running from
source) · [General settings](docs/guide/settings.md) · [The database](docs/guide/mariadb.md)

## Updating

```sh
docker compose pull && docker compose up -d
```

An older version can't read a newer database, so RnHuntarr [saves a backup](docs/guide/installation.md#updating-and-backups) before an update changes it.

**Coming from version 0.2.345 or older without MariaDB?** Newer versions need it, and don't start until you have
[moved your data over](docs/guide/mariadb.md#moving-over-from-sqlite).

## Contributing

Contributions are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers how the project is organised, how to build and
test it, and what a good pull request looks like.

## Acknowledgements

RnHuntarr follows the ideas of Huntarr and newtarr but contains no code from either: it was written from a
behaviour specification ([docs/SPEC.md](docs/SPEC.md)).

## License

[MIT](LICENSE). RnHuntarr reaches its database with Oracle's MySQL Connector for Entity Framework Core
(`MySql.EntityFrameworkCore`), licensed GPL-2.0 with the Universal FOSS Exception, which allows its use in MIT
projects.
