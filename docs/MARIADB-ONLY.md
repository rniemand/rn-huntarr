# MariaDB only: removing SQLite — specification

Status: **ready to build**. All work happens on the branch `feature/mariadb-only`. Progress is tracked in §8; the kick-off
prompt is §10. Written against v0.2.345.

## 1. Goal

RnHuntarr stores its data in MariaDB and nowhere else. SQLite as a choice of database goes, with everything that exists only
because there were two: the engine switch, the second migration set, the second model, the copy between them, and the backup
format that went through SQLite.

**What gets better**

- One migration per model change instead of two. 209 generated files go (104 SQLite migrations): the migrations folder shrinks
  from 14 MB to 6 MB, and the app's DLL from 13.9 to about 12 MB (measured).
- One `HuntarrDb` instead of a base class and a derived one. `SqliteImport.cs` goes; a backup reader and writer of its own (§4.3) takes its place.
- One way to start, back up, restore and test.

**What does not**

- RnHuntarr on MariaDB won't run noticeably faster: hardly any code on that path checks the engine today. The gain is in
  building, reviewing and changing it.
- `dotnet test` gets slower and always needs Docker. Measured: 52 s on SQLite, 101 s on MariaDB, for the same suite.

## 2. Decisions

| # | Decision | Why |
|---|---|---|
| D1 | **The last SQLite version is the way over.** The new version has no code that reads `rn-huntarr.db` or an old backup. Whoever still has either starts v0.2.345 (or whichever version is the last before the merge) once with MariaDB; it copies everything. | Owner's choice. Keeping an importer would keep most of what this removes. |
| D2 | **Never start empty by surprise.** An empty MariaDB database with an `rn-huntarr.db` in the config folder stops startup and says what to do. | Otherwise an update looks like all data is lost. |
| D3 | **`lines.db` stays** (MEDIA-78, the subtitle index). It is a cache in a file of its own, not part of the compatibility layer. | Owner's choice. Tried on MariaDB 11.4: words under 3 letters aren't indexed (`"I am"` finds nothing) and a phrase can't end in a half-typed word. |
| D4 | **The package becomes `Microsoft.Data.Sqlite`**, used by `Watch/SpokenLines.cs` and `Watch/LineIndexer.cs` only. `Microsoft.EntityFrameworkCore.Sqlite` goes. `Microsoft.EntityFrameworkCore.Relational` is named instead, as it was the one that brought EF 10.0.16; the provider asks for 10.0.12. | D3. |
| D5 | **`DB_ENGINE` goes.** `DB_CONNECTION_STRING` is required. A leftover `DB_ENGINE=mariadb` or `mysql` is ignored; `sqlite` stops startup and says why (DB-16). | Existing MariaDB installs keep working without a change. |
| D6 | **The backup is a zip of JSON lines**, one file per table, plus a manifest and the keys (§4.3). Not `mariadb-dump`: that needs a client in the image and on every development machine, and restoring would run whatever SQL is in an uploaded file. | No new dependency; values travel as parameters. |
| D7 | **A restore rebuilds the tables** at the version the backup was made with, fills them, and then applies the newer migrations (§4.4). | So the data changes in later migrations also happen to restored data. |
| D8 | **The contexts merge into `HuntarrDb`** and the MariaDB migrations move to `Data/Migrations`, keeping their ids. No migration is added, changed or squashed. | Existing databases know migrations by id. Tried: after the merge EF sees no model changes. |
| D9 | **MariaDB 10.11 and 11.4** stay the tested versions. | As now. |
| D10 | **The release that removes SQLite has no migration of its own**: its tables are those of the last SQLite version. | So that version can still open the database, which is the way back (§5). |

### Not in scope

Squashing migrations; another EF provider; MySQL support; moving `lines.db`; tuning queries.

## 3. Requirements

These go into `docs/SPEC.md` in R7. New ids: DB-16, DB-17, OPS-17, OPS-18.

| ID | Requirement |
|---|---|
| DB-02 (changed) | All state is in the MariaDB database named by `DB_CONNECTION_STRING`. Missing, invalid, or without `Server=` or `Database=`: startup stops saying what to set, never showing the password. |
| DB-13 (changed) | `dotnet test` runs the whole suite on MariaDB (Testcontainers, needs Docker); CI on 10.11 and 11.4. A test fails when the model has changes without a migration. |
| DB-16 | `DB_ENGINE` is ignored, except `sqlite`: startup stops saying that SQLite is no longer supported, with the steps of DB-17's message when `rn-huntarr.db` exists. |
| DB-17 | When `{CONFIG_DIR}/rn-huntarr.db` exists and the MariaDB database holds no RnHuntarr data, startup stops before creating a table. The message names the last SQLite version, how to move the data over, and how to start empty instead (move the file away). The file is never read, changed or deleted. When the database does hold data, the file is ignored, and a warning in the log says so at each start. |
| OPS-17 (replaces OPS-08's and OPS-13's format) | A backup is the zip of §4.3, as of one moment while the app goes on writing. |
| OPS-18 | A zip with an `rn-huntarr.db` and no manifest is refused with a 400 that says which version can restore it. It stays listed under Saved backups, where it can be downloaded and deleted. |
| OPS-14 (changed) | A restore goes as §4.4. When it fails, the data from before is put back and `restore_problem` says why. |
| OPS-10, 11, 12, 15, 16 | Unchanged for the user. OPS-15's backup has the tables as the version before had them. |
| DB-01, 07, 08, 09, 10, 12 | Withdrawn. `database` goes from `GET /api/system/info`, and "· database …" from Settings. |
| DB-03, 04, 05, 06, 11, 14, 15 | Unchanged. |

## 4. Design

### 4.1 Configuration and startup

`Data/DatabaseConfig.cs` loses `Engine`, `Sqlite`, `MariaDb`, `SqlitePath` and `IsMariaDb`; `_maria` is no longer nullable;
`OpenMariaDb()` becomes `Open()`; `Register` has one line. `Program.cs` loses `restored` and the call of
`Backup.ApplyRestore(configDir)`.

Startup, in this order:

```
1. DatabaseConfig.From: read and check DB_CONNECTION_STRING (DB-02, DB-16)
2. wait for the server, create the database if it's missing (DB-03, DB-04; as now)
3. restore-pending exists → restore it (§4.4). It leaves a database that is up to date.
4. rn-huntarr.db exists and the database is empty → stop (DB-17)
5. migrations are pending → back up first when some are applied (OPS-15), then Migrate()
6. Seed(), and on as now
```

- **Step 3 comes before step 5.** Today the order is the other way round. A restore cut short leaves tables without a migration
  history, and `Migrate()` would fail on them.
- **"Empty" in step 4** is: no applied migrations, or `general_settings` has no row. The second half matters: a copy that
  failed in the old version leaves a database that is migrated but empty. `Seed()` always adds that row, so an install that
  has ever started is never taken for empty.

Message of DB-17 (the version is one constant, `DatabaseConfig.LastSqliteVersion`; R8 checks it):

> rn-huntarr.db in {config dir} holds data of an RnHuntarr that used SQLite. This version only uses MariaDB, and the database
> {name} is empty. To move your data over, start version 0.2.345 once with DB_ENGINE=mariadb and the same DB_CONNECTION_STRING:
> it copies everything. Then start this version again. To start empty instead, move rn-huntarr.db out of that folder.

Without `DB_CONNECTION_STRING`: "RnHuntarr needs a MariaDB database: set DB_CONNECTION_STRING, e.g. Server=mariadb;Database=…",
followed by the message above when the file exists (then, and with `DB_ENGINE=sqlite`, without "and the database … is empty": nobody looked).

### 4.2 One context

- `HuntarrDb` becomes sealed with one constructor. It takes over `Collation`, `KeyLengths` and the body of
  `MariaDbHuntarrDb.OnModelCreating`: the part before `base.OnModelCreating(b)` goes at the **start** (the lists must be
  properties before the snake-case loop), the part after it at the **end**.
- `Data/MariaDbHuntarrDb.cs` keeps `MariaDbOptions` (`UseMariaDb`, `SqlFixes`) and one design-time factory; rename it to
  `Data/MariaDbOptions.cs`.
- Delete `Data/Migrations/*.cs`, then `git mv Data/Migrations/MariaDb/* Data/Migrations/`. In the moved files replace the
  namespace `RnHuntarr.Data.Migrations.MariaDb`, `typeof(MariaDbHuntarrDb)` and `MariaDbHuntarrDbModelSnapshot` (rename that
  file to match). Nothing else in them changes.
- **Check:** `HasPendingModelChanges()` is false, there are 64 migrations (or as many as main has by then), and
  `git diff -M main` shows only those three replacements in the moved files.

### 4.3 The backup format

```
manifest.json               {"format": 1, "version": "0.2.346", "migration": "20261230175535_JobsParallel", "tables": {"arr_cache": 20000, …}}
data/<table>.jsonl          first line: the column names, as a JSON array; then one array of values per row
data-protection/key-*.xml   as now
```

A new `Data/DatabaseDump.cs` with three methods, in place of `SqliteImport.cs`:

- **`Write(HuntarrDb, ZipArchive)`**: one `RepeatableRead` transaction over all tables, read with plain ADO.NET and streamed. The tables
  and columns are those of the **last applied migration**, not of today's model, so it also works before an update (OPS-15):
  `IMigrationsAssembly.CreateMigration(…).TargetModel`. It throws when that migration is one this version doesn't know, as now. Tables that aren't RnHuntarr's are left alone. The manifest is written last.
- **`Check(ZipArchive, HuntarrDb)`** → what is wrong, or null. Needs no server. Known format and migration (else "from a newer version"),
  exactly the tables and columns of that migration, every line valid JSON with the right number of values, row counts as in
  the manifest. It also compares every entry's checksum: .NET 10 doesn't when it reads a zip (.NET 11 does).
- **`Load(ZipArchive, HuntarrDb)`**: §4.4, steps 1–4. It calls `Check` first, so a file that was damaged since it was uploaded drops nothing.

Values: null, booleans, numbers and strings as in JSON; `datetime` as `yyyy-MM-dd HH:mm:ss.ffffff`, `date` columns the same (MariaDB
drops the time), `time` as `c`, `Guid` as text. There are no binary columns; `Write` throws on a type it doesn't know instead
of guessing.

Table and column names go into SQL only after `Check` has matched them with the model. Inserts take up to 500 rows or about 1 MB each,
whichever comes first, so they stay under `max_allowed_packet`. Commands get 1800 s, as the export does now.

### 4.4 Restoring

`POST /api/system/restore` works as now up to the point where files are staged: `Check` instead of `Unpack` and
`SqliteImport.Check`; then the current data is saved as `before-restore-….zip`; then `restore-pending/` gets `backup.zip` and
`before.txt` (that backup's name); then the app stops.

At the next start:

1. Drop every RnHuntarr table and `__EFMigrationsHistory`, if they exist. RnHuntarr's tables are those in the target model of any
   migration, so leftovers of a restore that was cut short go too, and other tables in the database don't.
2. `Migrate(manifest.migration)`.
3. Fill the tables in one transaction and compare the row counts. The migration may have put rows in itself: empty each table first.
4. `Migrate()` to the current schema.
5. Copy the backup's keys in, then delete the others, so there is a whole set at any moment. Delete `restore-pending/`, after renaming it: half of it
   would be taken for an older version's.

**When it fails.** MariaDB can't roll back creating and dropping tables, so "nothing was changed" is no longer free:

- The database can't be reached (`DatabaseOutage.Is`): stop, keep `restore-pending/`; the next start tries again.
- Anything else: do steps 1–5 with the backup named in `before.txt` (its keys are the current ones), delete `restore-pending/`, start, and set
  `restore_problem`: "… Your data from before was put back."
- That fails too: stop with an error naming both files; keep `restore-pending/`.
- Cut short anywhere: the next start begins again at step 1. Every step can be repeated.
- `restore-pending/` without a `backup.zip` (left by an older version): change nothing, delete it, set `restore_problem`.

Tried in a throwaway project on MariaDB 11.4: 20,001 rows out in 1.6 s, tables dropped and rebuilt five migrations back in
0.7 s, rows in again in 2.8 s, then migrated up. Unicode, microseconds, dates and Guids came through intact.

### 4.5 Smaller leftovers

| Where | Change |
|---|---|
| `Arr/SearchEndpoints.cs:84` | Keep `Task.Run` (the build also does a lot of work on the CPU); fix the comment. |
| `HistoryEndpoints.cs:128` | Delete the comment: MariaDB's `LOWER()` also folds "É". Add that case to `HistoryTests`. |
| `Data/HuntData.cs:3`, `MariaDbTests.Queries_behave_as_on_SQLite` | Comments and a name that compare with SQLite. |
| `SystemEndpoints.cs` | `Database` goes from `SystemInfo`. |
| `ui/src/pages/Settings.svelte:37,351,655`, `Scheduling.svelte:19` | `database` goes; the restore dialog always gives the "some minutes" text. |
| `ui/src/lib/whatsNew.ts` | One line for admins. Leave the old lines. |

### 4.6 Development, tests and deployment

- **Tests:** every `TestApp` and `HuntHarness` gets a database from `MariaDb.Clone` and drops it afterwards. `RNH_MARIADB` and
  `RNH_TEST_DB` go; `MariaDbFact` and `MariaDbTheory` become `Fact` and `Theory`. `RNH_MARIADB_IMAGE` stays.
- **CI:** the `build` job tests on 11.4. The `mariadb` job stays for 10.11 only.
- **Development:** a new `docker-compose.dev.yml` with MariaDB 11.4 on `127.0.0.1:3308` and a named volume (3307 is taken
  by another project's MariaDB on the owner's PC: never connect to that one).
  `launchSettings.json` gets the matching `DB_CONNECTION_STRING`, so `dotnet run` and `.claude/launch.json` work after
  `docker compose -f docker-compose.dev.yml up -d`.
- **Deployment:** `docker-compose.yml` and the README's quick start get MariaDB as a normal service, with `depends_on`.

## 5. Risks

| Risk | What we do about it |
|---|---|
| Someone on SQLite pulls `:latest` | DB-17 stops before anything is changed. The release note and the guide have the steps. |
| Old backups can't be restored directly | OPS-18 says how: v0.2.345 with an empty MariaDB database, then update. R7 puts the steps in the guide. |
| Going back to the last SQLite version | It can't read the new backups. Right after the update it needs none: it opens the same database (D10), with `DB_ENGINE=mariadb` set **again**, or it starts on SQLite. After a later update: restore the `before-update-to-….zip` in the first MariaDB-only version, then start the old one. R7 documents both. |
| A restore fails halfway | The way back in §4.4, with a test for each case. |
| Tests that only passed on SQLite | The whole suite passes on MariaDB already (1542 passed). Only `HuntHarness` and the tests that set `DB_ENGINE` have never run there. R1 does those first. |
| The test run gets too slow | R1 records the time. Above 2.5 minutes, have harnesses reuse databases before going on. |
| `main` gets a migration meanwhile | Merge `main` into the branch before each part. Its MariaDB migration comes along; its SQLite one is deleted from R5 on. Update `LastSqliteVersion` in R8. For D10, main's last SQLite release must have every migration the branch has. |
| The provider (`MySql.EntityFrameworkCore`) is now the only way | It already runs the MariaDB installs. Its workarounds (`SqlFixes`) stay as they are. |

## 6. Rules while building

- Never touch real data: not `src/RnHuntarr/config`, nor any MariaDB server other than test containers and the one of
  `docker-compose.dev.yml`.
- The id and contents of a MariaDB migration never change, apart from the three replacements in §4.2.
- Every part ends with `dotnet build` without warnings and all tests passing, and with its own commit on the branch.
- No push, no merge and no version bump unless the owner asks.

## 7. Parts

Each fits in one sitting. In this order: every part leaves the branch working.

**R1. The tests run on MariaDB.** No change to the app.
- `TestApp`: MariaDB by default; only `DB_ENGINE=sqlite` in a test's settings still gives SQLite (until R3).
- `HuntHarness`: a cloned database instead of SQLite in memory, dropped in `Dispose`. Remove `CopyMigrated`.
- Remove the two switches and the two attributes (§4.6). Update `ci.yml`.
- `AuthTests.Reset_auth_…`: prepare the data in the app's MariaDB database. `DatabaseOutageTests`: drop `DB_ENGINE`.
  `DatabaseTests`: no file is made.
- *Done when:* a plain `dotnet test` passes on 11.4 and on 10.11, only the three `ArrIntegrationTests` are skipped,
  each harness drops its database, and the time it takes is in §9.

**R2. `DatabaseDump`.** New class, not used yet.
- `Write`, `Check`, `Load` as in §4.3 and §4.4 (steps 1–4).
- Tests: every table with `MariaDbTests.Sample` rows there and back; a dump made one migration back and one made at the first migration, loaded and
  migrated up; more rows than one insert takes; new ids go on after the loaded ones; other tables in the database are left alone; each
  reason `Check` can give; a load cut short and done again.
- *Done when:* these pass on both versions.

**R3. Only MariaDB at startup.**
- `DatabaseConfig` and `Program.cs` as in §4.1, but the restore stays where it is until R4. DB-16 and DB-17.
- Delete the copy at startup, `Backup.ApplyRestore(configDir)`, the `IsMariaDb` branches in `Backup.cs`, and the tests of only those. Backups still
  hold a SQLite file here.
- `BackupTests` loses `settings: Sqlite` and runs on MariaDB; its tests that open or place an `rn-huntarr.db` in the config folder go. So does
  `A_backup_holds_every_row_…`, which fills its database through the copy: R2 tests the same.
- `docker-compose.dev.yml` and `launchSettings.json`.
- Tests: no connection string; `DB_ENGINE` as `sqlite`, `mariadb` and `mysql`; the file with a new, a migrated but empty, and a used database;
  the file is byte for byte the same afterwards.
- *Done when:* the app starts with `dotnet run` on the development database, and stops with the right message when there is an `rn-huntarr.db`
  in a temporary config folder.

**R4. Backups without SQLite.**
- `Backup.cs` uses `DatabaseDump` for all four: download, schedule, before an update, before a restore. Restore as in §4.4, and startup in the
  order of §4.1. OPS-18.
- Delete `SqliteImport.cs` and `MariaDbCopyTests.cs`, after moving its backup and restore tests to `BackupTests.cs`
  (`Both_migration_sets_go_on_alike` goes with it).
- Tests: each case under "When it fails" in §4.4; an old zip is refused with the version in the message; the old session still works after
  a restore, as the keys came along.
- *Done when:* these pass, and in the browser: download a backup, change something, restore it, and the change is gone.

**R5. One context, one migration set.**
- §4.2, and the packages (D4).
- `DatabaseOutageTests`: `ConfigureDbContext<HuntarrDb>` again (§9, R1).
- `Both_contexts_have_a_migration_…` becomes one check; `Upgrading_sqlite_…` goes.
- *Done when:* the check in §4.2 holds; a database made by `main` starts on the branch with nothing pending; and
  `dotnet ef migrations add Try --project src/RnHuntarr --output-dir Data/Migrations` gives an empty migration (delete it again).

**R6. Leftovers.**
- §4.5.
- *Done when:* `git grep -niE "sqlite|rn-huntarr\.db" -- src tests ui` finds only `lines.db` code, DB-16, DB-17 and OPS-18 with their
  tests, and old `whatsNew` lines; `npm run build` and `npm test` pass; Settings and Scheduling look right in the browser.

**R7. Documentation and deployment files.**
- `docker-compose.yml`, the README's quick start and licence note. `docs/guide/installation.md`: variables, folders, restoring by hand. By hand
  now means: put the zip in `config/backups`, start on an empty database, and pick it under Saved backups.
- `docs/guide/mariadb.md` becomes "The database": setting it up, moving over from SQLite, old backups, going back a version.
- `docs/SPEC.md`: §3 above, ARCH-07, ARCH-08, CACHE-16, the diagram, the file list and D-1. `CONTRIBUTING.md` and the conventions in `docs/PLAN.md`: one
  migration, Docker needed. `DATABASE.md`: a note on top that this document replaces its SQLite parts. The `*_PROMPT.md` files, `CACHE.md` and `USERS.md`
  where they ask for two migrations.
- *Done when:* the README's quick start works as written, in an empty folder, with an image built from the branch.

**R8. Final check.**
- Merge `main` in, and check D10: the same migrations on both. Set `LastSqliteVersion` to main's last release, and check that its image is on Docker Hub: DB-17 sends people there.
- `./scripts/check.ps1`, the suite on 10.11, and `RNH_INTEGRATION=1` for `ArrIntegrationTests`.
- With Docker images and throwaway folders, the whole way over: main's last release on SQLite with some data → the new version refuses → the last release
  with MariaDB copies → the new version starts with everything there. Then the same for an old backup, and the way back to the last release (§5).
- `/code-review` on the branch.
- *Done when:* all of this passes. Then ask the owner about pushing, merging and the version number.

## 8. Progress

| Part | Status |
|---|---|
| R1 The tests run on MariaDB | done |
| R2 `DatabaseDump` | done |
| R3 Only MariaDB at startup | done |
| R4 Backups without SQLite | done |
| R5 One context, one migration set | done |
| R6 Leftovers | done |
| R7 Documentation and deployment files | done |
| R8 Final check | done |

**For the owner, before R3 is used on your machine:** `src/RnHuntarr/config/rn-huntarr.db` is your development data. To keep it, start
`main` once with `DB_ENGINE=mariadb` and the connection string of `docker-compose.dev.yml`. To start fresh, move the file away. Until then the
branch stops with the message of DB-17, as it should.

## 9. Notes

Newest first: what turned out differently, and test times.

- **R8**: `check.ps1` with `RNH_INTEGRATION=1`: all 1551 passed on 11.4, the 3 with real *arrs included, and the UI's checks; 1548 passed on 10.11.
  - `main` had nothing new and is at 0.2.345, whose image is the newest on Docker Hub; its 64 migrations are the branch's (D10).
  - With images: 0.2.330 on SQLite → the branch refuses, with the old compose file and with the new one, and makes no table → 0.2.345 copies → the branch
    has the same accounts, instances, schedule, settings and preferences, still signed in → 0.2.345 with `DB_ENGINE=mariadb` has them too → and the branch again.
    A backup of 0.2.330 is refused, and gets in by the guide's steps. A new backup goes back in from an upload.
  - A row larger than the server's `max_allowed_packet` fails the restore, is not taken for an outage, and the data from before comes back.
  - `/code-review` found that a newer `rn-huntarr.db` was ignored without a word beside a database with older data (MariaDB tried once, then back to
    SQLite). Startup still can't tell which is newer, so it warns in the log, and the guide says what to do.
  - 0.2.345 updates the tables in `rn-huntarr.db` before it copies them, so an older version can only use a copy made before. It also deletes a
    `restore-pending` of a newer version. The guide says both now.
  - `BackupTests.ToldToRestore` asked the app for a service after telling it to stop, which failed now and then. It asks before now.
  - Not tried with images: going back after an update with a migration of its own, as there is none yet. `BackupTests` has it with older tables.
- **R7**: 1548 passed on both versions, 113 s on 11.4 and 107 s on 10.11.
  - The README's compose file, with only the image's name changed, was up 23 s after `docker compose up -d` in an empty folder. Setting up an account
    worked, and so did restoring by hand as in the guide: `DROP DATABASE` as RnHuntarr's own user, start, set up any account, restore.
  - ARCH-04 changed too: it said that all state is under `/config`. OPS-13 is withdrawn, as OPS-17 replaces it.
  - `docs/guide/mariadb.md` kept its name, for links from outside. Its steps for moving over, old backups and going back are written from §5 and the
    code; R8 tries them with images. They name 0.2.345 and 0.2.346: R8 checks both versions there too.
- **R6**: 1548 passed on both versions, 107 s on 11.4 and 106 s on 10.11; the UI's 214 tests pass.
  - The line in `whatsNew.ts` tells admins to make a new backup, as that is what they notice. It says 0.2.346 and 0.2.345: R8 checks both versions.
- **R5**: 1546 passed on both versions, 115 s on 11.4 and 106 s on 10.11.
  - `ArrCache._storing` was done here and not in R6: `IsSqlite()` went with the package. So were the commands in `CONTRIBUTING.md`, which no longer worked.
  - A database made by `main` (v0.2.345) started on the branch with nothing pending; its dump was the same before and after.
- **R4**: 1547 passed on both versions, 116 s on 11.4 and 103 s on 10.11.
  - Killing the server while 250,000 history rows were going in: startup stopped with the reason, and the next one restored all of it in 23 s.
    Such a backup takes 2 s to make and is 6.6 MB.
  - Restoring goes through all 64 migrations, or as many as the backup has: 11 s on Docker Desktop for a backup with hardly any data.
- **R3**: 1542 passed on both versions, 116 s on 11.4 and 100 s on 10.11.
  - `/api/system/info` answers a fixed `"mariadb"` for `database` until R6 removes it, as the pages still read it.
  - A backup no longer goes through `VACUUM INTO`: the export is a new SQLite file already.
  - The development database must be empty, or not there, until the old data is moved over (see the owner's note in §8): once the branch has started on
    it, `rn-huntarr.db` is ignored.
  - `CastVideoTests` waited hardly longer than the 10 s after which the app first saves a place, and failed once. It waits longer now.
- **R2**: `DatabaseDump` and `DatabaseDumpTests` (8 tests; the whole suite: 1550 passed, 114 s on 11.4 and 103 s on 10.11). An older dump is compared with the same rows taken through the
  migrations in place: every table has to come out the same. Changed in §4.3: the checksums, and `Load` checks again.
- **R1**: 1542 passed in 90 to 108 s, on 11.4 and on 10.11; only the three `ArrIntegrationTests` are skipped.
  - One run at a time: a run uses about 16,000 to 17,000 sockets at its peak (Windows has 16,384 ports for outgoing connections). Two runs side by
    side fail with "lacked sufficient buffer space". If a single run ever does, have harnesses reuse databases (§5).
  - `DatabaseOutageTests` add their interceptor with `ConfigureDbContext<MariaDbHuntarrDb>`: on `HuntarrDb` it isn't used. R5 changes it back.
  - `CleanupTests` never stopped its app or dropped its database: xUnit 2 doesn't call a test class's `IAsyncDisposable`.
  - Two tests failed now and then, on races that were there before and that MariaDB's slower answers make likelier. The app is unchanged; the tests
    no longer run into them. `Encoder.RunNext` decides whether someone watches before it waits for its turn, so a file queued in between is still
    taken. `WakeUps.Look` doesn't check that it was the one to mark a wake-up as done, so two calls at once ring twice; only its own loop calls it.
  - Tests that name their own database (`MariaDbTests`, `MariaDbCopyTests` (gone in R4), `MariaDbStartupTests`, one in `UserAccountTests`) leave it for the
    container's end, as before.

- Before the work (v0.2.345, on the owner's PC): 1526 passed in 52 s on SQLite; 1542 passed in 101 s on MariaDB 11.4.

## 10. Kick-off / pick-up prompt

Paste this into a new session, the first time and every time after:

```
You are removing SQLite from rn-huntarr (.NET 10 backend in src/RnHuntarr, EF Core 10, Svelte 5 UI in ui/), so that MariaDB is the
only database. The spec is docs/MARIADB-ONLY.md. Read all of it first; its decisions are made, so don't reopen them.

1. All work happens on the branch feature/mariadb-only. Check it out, or create it from main if it doesn't exist. If the spec isn't
   committed yet, commit it there first. If there are uncommitted changes you didn't make, stop and ask.
2. Check that Docker is running; every test run needs it.
3. In §8, take the first part that isn't done. If one is "in progress", look at git log and git status and finish it.
   Mark it "in progress".
4. Merge main into the branch if it has moved on (§5 says what to do with new migrations).
5. Read the code that the part touches before you change it, and find every caller. The line numbers in the spec are from v0.2.345.
6. Do that part only, following §4 and the rules in §6. Its "Done when" list is the bar: run every check in it, and report failures as they are.
7. Set the part to "done" in §8, add to §9 what turned out differently, correct the spec where it was wrong, and commit it all together,
   citing the ids (DB-…, OPS-…). Don't push, merge or bump the version.
8. Tell me what changed, what you checked and what you couldn't. Then ask whether to go on with the next part.

If something isn't in the spec and changes what users see or could lose data, ask me before you build it.
```
