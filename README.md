# rn-huntarr

A .NET 10 + Svelte 5 replacement for Huntarr. Work in progress; see `docs/SPEC.md` and `docs/PLAN.md`.

## Docker

```yaml
services:
  rn-huntarr:
    image: niemandr/rn-huntarr:latest   # https://hub.docker.com/r/niemandr/rn-huntarr
    container_name: rn-huntarr
    ports:
      - "9705:9705"
    volumes:
      - ./config:/config
    environment:
      - TZ=Europe/Amsterdam   # your IANA time zone (logs, cap hours, schedules)
      - PUID=1000             # owner of ./config; the app runs as this user, never root
      - PGID=1000
    restart: unless-stopped
```

`docker compose up -d`, then open http://localhost:9705 to create the account. Everything lives in `./config`
(database, data-protection keys, logs); files are created `0600`. Instead of `PUID`/`PGID` you can use Docker's
`user: "1000:1000"`, as long as `./config` is already writable by that user. `PORT` changes the listening port.
The image has a `/ping` healthcheck. To build from source instead, use the repository's `docker-compose.yml`
(`build: .`).

To build the image and publish it to Docker Hub (run `docker login` first), use
`./scripts/docker-publish.ps1 -User niemandr`. It first runs `dotnet test` and stops if any test fails (`-SkipTests` skips this), then tags `niemandr/rn-huntarr:<version>` and `:latest`, and pushes only
if the build succeeds. Add `-Platform linux/amd64,linux/arm64` for a multi-arch image, or `-NoPush` to build only.

## Development

- UI: `cd ui && npm ci && npm run build` builds into `src/RnHuntarr/wwwroot` (not committed).
- App: `dotnet run --project src/RnHuntarr` serves API and UI on http://localhost:9705 (config in `src/RnHuntarr/config`).
- UI with hot reload: run the app, then `cd ui && npm run dev` and open http://localhost:5173 (it proxies `/api`).
- Tests: `dotnet test`.
