# Contributing to RnHuntarr

Thanks for helping out. Bug reports, ideas and pull requests are all welcome.

## Reporting bugs and asking for features

Open an [issue](https://github.com/rniemand/rn-huntarr/issues) and include:

- what you expected and what happened instead;
- your RnHuntarr version (bottom of the sidebar) and the versions of the *arr apps involved;
- relevant lines from **Logs** (turn on **Settings → General → Enable verbose logging** for more detail).
  Remove API keys and host names you don't want to share.

## How the project is organised

| Path | What's there |
|---|---|
| `docs/SPEC.md` | What RnHuntarr does. Every behaviour has a stable requirement ID (`HUNT-04`, `UI-09`, …) and design decisions are listed in §19 |
| `docs/PLAN.md` | The work, split into small slices (`S01`, `S02`, …), with a progress table and implementation notes |
| `src/RnHuntarr` | The ASP.NET Core app (.NET 10): minimal APIs, the hunt engine, EF Core on SQLite |
| `ui` | The web UI (Svelte 5 + TypeScript, built with Vite into `src/RnHuntarr/wwwroot`) |
| `tests` | xUnit tests, with recorded *arr responses in `tests/Fixtures` |

## Development setup

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js 22](https://nodejs.org).

```sh
cd ui && npm ci && npm run build && cd ..
dotnet run --project src/RnHuntarr      # http://localhost:9705, data in src/RnHuntarr/config
```

For the UI with hot reload, keep the app running and run `npm run dev` in `ui/` (<http://localhost:5173>).

## Making a change

1. **Start from the spec.** If your change alters behaviour, update `docs/SPEC.md` first (add or change the
   requirement, and note any decision in §19), so the spec stays the source of truth.
2. **Branch** from `main`, e.g. `slice/S42-short-name` or `fix/short-name`.
3. **Keep it small.** One feature or fix per pull request, and the simplest design that does the job.
4. **Test it.** New logic needs xUnit tests. Use the fixtures and fakes in `tests/` (`FakeArr`, fake
   `TimeProvider`) rather than real servers or real time.
5. **Changing the database model?** Add a migration for **both** databases, with the same name, and check that
   any `defaultValue:` or hand-written SQL is right in both files:

   ```sh
   dotnet tool restore
   dotnet ef migrations add <Name> --project src/RnHuntarr --context HuntarrDb --output-dir Data/Migrations
   dotnet ef migrations add <Name> --project src/RnHuntarr --context MariaDbHuntarrDb --output-dir Data/Migrations/MariaDb
   ```

   A test fails if either is missing. To run the tests on MariaDB too (needs Docker), set `RNH_MARIADB=1` and
   `RNH_TEST_DB=mariadb`.
6. **Check it all passes** before you open the pull request. `./scripts/check.ps1` (PowerShell) runs all of this, side by
   side where it can:

   ```sh
   cd ui && npm run build && npm test && cd ..  # the build runs svelte-check, which must be clean too
   dotnet build          # must have no warnings
   dotnet test
   ```

   While you work, run only what you're changing: `dotnet test --filter "FullyQualifiedName~MediaTests"`.

7. **Check UI changes in a browser**, on a desktop width and a phone width. UI styles live in `ui/src/app.css`;
   reuse the shared controls and components (`Tabs`, `Modal`, `IconButton`, …) rather than styling a page on
   its own.
8. **Update `docs/PLAN.md`** with a short note on what you did and anything non-obvious. Can people do something new? Add a line in
   plain words to `ui/src/lib/whatsNew.ts`, with the version it will be in; they are told once (UPD-03).
9. **Write a clear commit message** that cites the requirement IDs it touches, e.g.
   `Add library counts to Home (STAT-05)`.

## Ground rules

- **No code from Huntarr or newtarr.** They are GPL-3.0 and RnHuntarr is MIT, so copying their code is not
  allowed. Work from the behaviour described in `docs/SPEC.md`.
- **Security matters.** API keys are never sent back to the browser, every write needs the CSRF header, and
  destructive actions ask for confirmation. Keep it that way.
- **Be kind** in issues and reviews.

## Publishing the Docker image (maintainers)

Run `docker login` first, then:

```powershell
./scripts/docker-publish.ps1 -User niemandr
```

It runs `dotnet test` first and stops if a test fails (`-SkipTests` skips this), then tags
`niemandr/rn-huntarr:<version>` and `:latest` and pushes only if the build succeeds. Add
`-Platform linux/amd64,linux/arm64` for a multi-arch image, or `-NoPush` to build only.

## AI-assisted contributions

This project was written entirely with [Claude Code](https://claude.com/claude-code), and AI-assisted pull
requests are welcome. The same bar applies: you are responsible for what you submit, so read the diff, run the
checks and test the change yourself. `docs/DEV_PROMPT.md` has the prompt used to drive the work slice by slice.
