# rn-huntarr

A .NET 10 + Svelte 5 replacement for Huntarr. Work in progress; see `docs/SPEC.md` and `docs/PLAN.md`.

## Development

- UI: `cd ui && npm ci && npm run build` builds into `src/RnHuntarr/wwwroot` (not committed).
- App: `dotnet run --project src/RnHuntarr` serves API and UI on http://localhost:9705 (config in `src/RnHuntarr/config`).
- UI with hot reload: run the app, then `cd ui && npm run dev` and open http://localhost:5173 (it proxies `/api`).
- Tests: `dotnet test`.
