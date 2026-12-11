# RnHuntarr

> [!IMPORTANT]
> 🤖 **This project is 100% AI vibecoded.** Every line of code, test and doc was written by
> [Claude](https://claude.com/claude-code) (Anthropic), steered by a human. Review it like you would any other
> third-party code before trusting it with your media library.

[![CI](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml/badge.svg)](https://github.com/rniemand/rn-huntarr/actions/workflows/ci.yml)
[![Docker Hub](https://img.shields.io/docker/pulls/niemandr/rn-huntarr?logo=docker&label=docker%20pulls)](https://hub.docker.com/repository/docker/niemandr/rn-huntarr)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

RnHuntarr keeps your *arr apps searching for **missing** and **upgradable** media, a little at a time, so your
indexers don't get hammered. It's a from-scratch replacement for Huntarr, built with .NET 10 and Svelte 5, and runs
as a single small Docker container.

![Home dashboard](docs/images/home.png)

## Supported apps

| App | What RnHuntarr does |
|---|---|
| **Sonarr** (v3 API) | Searches missing and cutoff-unmet episodes, as episodes, season packs or whole shows |
| **Radarr** (v3 API) | Searches missing and cutoff-unmet films, by release date type |
| **Lidarr** (v1 API) | Searches missing and cutoff-unmet albums, by album or by artist |
| **SABnzbd** | Shows the download queue and download totals on Home; pause and resume the queue or one item |

Up to 9 instances of each, each with its own settings.

## Features

- **Steady, gentle hunting**: a set number of items per cycle, a wait between cycles, an hourly search cap and a
  download-queue limit, per instance.
- **No repeat searches**: an item is skipped for a set number of hours after it was searched.
- **Live dashboard**: connection status, hunt counters, hourly cap usage and library counts (missing, cutoff
  unmet, upcoming, queued) for every instance, with each app's recent searches one tab away.
- **Scheduling**: pause, resume or change the API limit at set times, for everything, one app or one instance.
- **Daily download limit**: on a capped connection, stop searching for the rest of the day once SABnzbd has
  downloaded a set number of GB (Settings → General → Downloads; 0 = off). Searching resumes at midnight.
- **Automatic import**: give an instance an import folder and its Home row gets a button that asks Sonarr, Radarr
  or Lidarr to scan that folder and import what it finds.
- **History and logs**: a searchable record of every item searched, and live, filterable logs.
- **Secure by default**: one local account with optional two-factor sign-in (TOTP); or skip sign-in on your home
  network, or behind your own SSO proxy.

| App settings | History |
|---|---|
| ![Sonarr settings](docs/images/sonarr.png) | ![History](docs/images/history.png) |
| ![Lidarr settings](docs/images/lidarr.png) | ![SABnzbd settings](docs/images/sabnzbd.png) |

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

3. Open <http://localhost:9705>, create your account, then add your instances under **Apps** (URL and API key,
   then **Test connection**).

Everything RnHuntarr stores (database, keys, logs) lives in `./config`.

<details>
<summary>More Docker options</summary>

- `PORT` changes the port the app listens on (default `9705`).
- Instead of `PUID`/`PGID` you can use Docker's `user: "1000:1000"`, as long as `./config` is already writable by
  that user.
- The image has a `/ping` health check.
- To build the image from source, use the repository's `docker-compose.yml` (`build: .`).

</details>

## Running from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js 22](https://nodejs.org).

```sh
cd ui && npm ci && npm run build && cd ..   # builds the UI into src/RnHuntarr/wwwroot
dotnet run --project src/RnHuntarr          # API and UI on http://localhost:9705
```

For UI work with hot reload, keep the app running, run `npm run dev` in `ui/` and open <http://localhost:5173>
(it proxies `/api` to the app).

## Contributing

Contributions are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers how the project is organised, how to build and
test it, and what a good pull request looks like.

## Acknowledgements

RnHuntarr follows the ideas of Huntarr and newtarr but contains no code from either: it was written from a
behaviour specification ([docs/SPEC.md](docs/SPEC.md)).

## License

[MIT](LICENSE)
