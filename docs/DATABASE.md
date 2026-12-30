# MariaDB storage — specification (`DB`)

> **Partly history.** SQLite is gone since the version after 0.2.345: [MARIADB-ONLY.md](MARIADB-ONLY.md) replaces everything here about SQLite, `DB_ENGINE`,
> two migration sets, `MariaDbHuntarrDb`, the copy and the backups. What it says about MariaDB itself (§5.4, §5.7 and the provider, D2) still counts.

Status: **done** (P1–P5). Work happens on `feature/mariadb`. Progress is tracked in §10; the kick-off prompt is §12.

## 1. Goal

RnHuntarr keeps all its state in one SQLite file, `{CONFIG_DIR}/rn-huntarr.db` (ARCH-08). Let users who already run a
MariaDB server keep that state there instead:

- **SQLite stays the default.** Nothing changes for anyone who doesn't opt in.
- **Opting in** is two environment variables: an engine switch and a connection string (§5.1).
- **On the first start with MariaDB**, RnHuntarr creates the schema in the (empty) MariaDB database, copies every row
  from the SQLite file into it, and from then on reads and writes only MariaDB. The SQLite file is left untouched.

## 2. Decisions

| # | Decision | Why |
|---|----------|-----|
| D1 | **Target server: MariaDB** (10.11 LTS and 11.4 LTS tested). MySQL 8.x is likely to work but is not tested or promised. | The owner runs MariaDB only. |
| D2 | **EF Core provider: Oracle's `MySql.EntityFrameworkCore` 10.0.x** (it depends on EF Core 10.0.12; we are on 10.0.16, fine). | Pomelo, the usual MariaDB-friendly provider, has no EF Core 10 release (latest is 9.0.0). Oracle's provider officially targets MySQL, so **part P1 is a go/no-go spike** proving it against MariaDB before anything else is built. Licence: GPL-2.0 with the Universal FOSS Exception, which allows shipping it in this MIT project; note it in README. |
| D3 | **Copy is automatic** at startup, when MariaDB is enabled, its database is empty and the SQLite file exists. A database that already holds data is never written to by the copy. | Owner's choice. |
| D4 | **One way, file kept.** The SQLite file is never modified by the copy (beyond being migrated to the current schema first, see §5.5) and never renamed. There is no MariaDB → SQLite copy. Turning MariaDB off again simply goes back to that (now stale) SQLite file. | Owner's choice. Keeps the old file as a backup. |
| D5 | **Two migration sets.** The existing SQLite migrations stay exactly as they are. MariaDB gets its own set, starting with one `Initial` migration generated from today's model, on a derived context `MariaDbHuntarrDb`. | The SQLite migrations hard-code SQLite column types (`TEXT`, `INTEGER`) and two contain SQLite-quoted SQL; rewriting history for existing installs is riskier than a second set. A fresh MariaDB database never needs the old data fix-ups because its data arrives by copy. |
| D6 | **Collation `utf8mb4_bin`** for every table and text column. | Matches SQLite's behaviour: case-sensitive `=` (paths, keys, track lookups) and binary `ORDER BY`. MariaDB's default case-insensitive collation would silently change queries such as `filePaths.Contains(j.OutputPath)` in `Encoder.Enqueue`. |
| D7 | **One RnHuntarr per database.** The database must be dedicated to RnHuntarr. | No cross-instance locking is needed; the copy's "empty" check is simple. |

## 3. Out of scope

- PostgreSQL, SQL Server, MySQL as a tested target.
- Copying MariaDB back to SQLite, or merging data from both.
- Moving the data-protection keys (`{CONFIG_DIR}/data-protection`), logs or the encode backup folder into the database:
  `/config` must still be a persistent volume.
- A UI for switching engines: it is an environment setting, like `CONFIG_DIR` and `PORT`.
- Reading the connection string from a file (`*_FILE` Docker secrets). Easy to add later if asked.

## 4. Requirements

| ID | Requirement |
|----|-------------|
| DB-01 | With `DB_ENGINE` unset, empty or `sqlite`, RnHuntarr behaves exactly as today. |
| DB-02 | With `DB_ENGINE=mariadb` (alias `mysql`, case-insensitive) RnHuntarr stores everything in the database named by `DB_CONNECTION_STRING`. Any other `DB_ENGINE` value, or `mariadb` without a connection string, or a connection string without a database name, stops startup with a log line saying exactly what to set. |
| DB-03 | At startup RnHuntarr waits up to 60 s for the MariaDB server to accept connections (it may start in the same compose file), then stops with a clear error naming host and port (never the password). |
| DB-04 | MariaDB schema changes go through the MariaDB migration set (D5), applied automatically at startup like the SQLite ones. If the database doesn't exist and the user may create it, it is created with `utf8mb4` / `utf8mb4_bin`; otherwise the error says how to create it. |
| DB-05 | Every table and text column on MariaDB uses `utf8mb4` / `utf8mb4_bin` (D6), whatever the database's default. |
| DB-06 | Every string column that is part of a key or index has a fixed maximum length on MariaDB (§5.4), so InnoDB can index it. |
| DB-07 | **Copy.** At startup with MariaDB: when every RnHuntarr table in MariaDB is empty and `{CONFIG_DIR}/rn-huntarr.db` exists, every row of every table is copied into MariaDB, keeping primary keys, before the app serves requests or starts its background services. |
| DB-08 | The copy runs in one MariaDB transaction and checks the row count of every table before committing. Any failure rolls back, leaves MariaDB empty, logs which table and why, and stops startup; the next start tries again. |
| DB-09 | Before copying, values that would not fit a MariaDB column (§5.4 lengths) are found; if any exist the copy is refused, naming table, column and the longest value's length. Nothing is truncated silently. |
| DB-10 | When MariaDB already holds RnHuntarr data, no copy is made; if the SQLite file also exists, an info line says it is ignored. The SQLite file is never deleted, renamed or written to by the copy. |
| DB-11 | The connection string's password never reaches a log line, error message or API response. |
| DB-12 | `GET /api/system/info` gives `database`: `sqlite` or `mariadb`; the Settings page's info line ("Server time … · time zone … · version …") adds "· database MariaDB" or "· database SQLite". |
| DB-13 | The whole automated test suite can run against MariaDB (CI job), and a test fails when either context has model changes without a migration. |

## 5. Design

### 5.1 Configuration

Read in `Program.cs` next to `CONFIG_DIR` / `PORT` (environment variables or any other ASP.NET configuration source):

| Name | Values | Default |
|------|--------|---------|
| `DB_ENGINE` | `sqlite`, `mariadb` (`mysql` accepted as an alias) | `sqlite` |
| `DB_CONNECTION_STRING` | A MySQL connector string, e.g. `Server=mariadb;Port=3306;Database=rnhuntarr;User=rnhuntarr;Password=…` | none |

The connection string is parsed with `MySqlConnectionStringBuilder` to validate it (DB-02) and to name host/port in
errors (DB-03). `UseMariaDb` (P1, `Data/MariaDbHuntarrDb.cs`) sets `CharSet=utf8mb4` and `UseAffectedRows=false` (the
connector's default) on every MariaDB connection: the server then reports *matched* rows, which is what SQLite's `changes()` reports and what code reading
`ExecuteUpdateAsync`/`ExecuteDeleteAsync` counts (ENC-15's claim, `CancelAll`) expects. Everything else the user sets
(SSL mode, timeouts) is passed through unchanged; without a `Default Command Timeout` it is 180 s (DB-15).

### 5.2 Contexts and registration

- `HuntarrDb` stops being `sealed` and gains a `protected HuntarrDb(DbContextOptions options)` constructor; the public
  `DbContextOptions<HuntarrDb>` one stays, so the SQLite path, its migrations (`[DbContext(typeof(HuntarrDb))]`) and the
  tests are unchanged.
- `MariaDbHuntarrDb : HuntarrDb` (in `Data/MariaDbHuntarrDb.cs`) overrides `OnModelCreating`: calls the base, then
  applies §5.4 (lengths, charset, collation).
- Registration: SQLite as today; MariaDB as
  `AddDbContext<HuntarrDb, MariaDbHuntarrDb>(o => o.UseMariaDb(connectionString))` (`UseMySQL` plus the fixes in
  §8), so every `HuntarrDb` consumer
  (endpoints, hosted services, `IServiceScopeFactory` users) is untouched.
- An `IDesignTimeDbContextFactory<MariaDbHuntarrDb>` with a dummy connection string lets
  `dotnet ef migrations add X --context MariaDbHuntarrDb --output-dir Data/Migrations/MariaDb` run without a server.
- EF caches the model per context type, so the SQLite and MariaDB models never mix.

### 5.3 Migrations from now on

Every model change needs **two** migrations, same name:

```text
dotnet ef migrations add <Name> --project src/RnHuntarr --context HuntarrDb --output-dir Data/Migrations
dotnet ef migrations add <Name> --project src/RnHuntarr --context MariaDbHuntarrDb --output-dir Data/Migrations/MariaDb
```

Hand-written `migrationBuilder.Sql(...)` data fix-ups must be written for each provider (SQLite quotes identifiers with
`"`, MariaDB with backticks; `primary`, `key` and `user` are reserved words in MariaDB). New defaults for existing rows
(`defaultValue: 1` style, as in `EncodingParallel`) must be fixed in both files. A test (DB-13) asserts
`HasPendingModelChanges()` is false for both contexts, so a forgotten MariaDB migration fails CI. Add the rule to
`docs/PLAN.md` Conventions and `CONTRIBUTING.md`.

### 5.4 MariaDB model differences

Applied only in `MariaDbHuntarrDb.OnModelCreating`:

- `UseCollation("utf8mb4_bin")` on the model and every table (P1: the collation implies the utf8mb4 charset; setting a
  charset explicitly makes the provider generate migration code that doesn't compile, see §8).
- Key and index string columns get a max length (InnoDB indexes up to 3072 bytes = 768 utf8mb4 characters per key):

| Table | Column | Max | Why indexed |
|-------|--------|-----|-------------|
| `app_defaults` | `app` | 16 | PK (ArrApp as text) |
| `searched_entities` | `entity_type` | 32 | PK part |
| `searched_entities` | `entity_key` | 255 | PK part |
| `hunt_skips` | `entity_type` | 32 | PK part |
| `hunt_skips` | `entity_key` | 255 | PK part |
| `arr_cache` | `key` | 255 | PK part |
| `health_hidden` | `key` | 255 | PK part |
| `prowlarr_grabs` | `title` | 700 | index |

  P1 checked them against the code that writes them: cache keys are short (`movie/42`, `tracks/artist/7`), health
  keys are a SHA-256 in hex (64), entity types are `episode`/`season`/`movie`/`album`-style words.
  `MariaDbHuntarrDb.KeyLengths` holds them; a test fails when a key or index string has no length. Every other string column stays unbounded (`longtext`) unless it already has a
  `[StringLength]` / `HasMaxLength`, which carries over.
- Generated (P1): Guids `char(36)`, `bool` `tinyint(1)`, `DateTime` `datetime(6)`, `long` `bigint`, enums `int`
  (ArrApp keeps its string converter).
- Converters the Oracle provider needs (P1, each found by the round-trip test):
  - `List<string>` (`trusted_proxies`, `schedules.days`, `notification_targets.events`): no primitive collections in the
    provider → stored as the same JSON text SQLite holds, so the copy moves it unchanged.
  - `DateTimeOffset` (`instances.deleted_at`): the provider drops the fraction of a second → stored as a UTC `DateTime`.
  - `TimeOnly` / `DateOnly` (notification quiet hours, `schedules.last_fired_on`): the provider can't read them back
    → stored through `TimeSpan` / `DateTime` in `time(6)` / `date` columns.
- `DateTime` precision drops from 100 ns (SQLite text) to 1 µs. The only equality comparisons on stored timestamps
  are on `hourly_caps.hour_start`, which is hour-aligned (P1 grep).

### 5.5 Startup sequence

Replaces the `db.Initialize()` block in `Program.cs` (still before `app.Run()`, so no hosted service touches the
database earlier). Since P2: `database.Migrate(db, log)` (`Data/DatabaseConfig.cs`), then `db.Seed()`.

```text
engine = sqlite  → db.Database.Migrate(); db.Seed()                   (what Initialize() did)

engine = mariadb →
  1. Wait for the server (DB-03): open a connection, retry every 2 s for 60 s; wrong credentials fail at once.
  2. Create the database if missing (DB-04: utf8mb4 / utf8mb4_bin, or an error with the SQL to run), then
     mariaDb.Database.Migrate()
  3. if every model table in MariaDB is empty:
       if {CONFIG_DIR}/rn-huntarr.db exists:
         sqlite = HuntarrDb on that file; sqlite.Database.Migrate()   (same schema version as the code)
         SqliteImport.Copy(sqlite, mariaDb)                           (§5.6; throws → startup stops)
     else if the SQLite file exists: log "MariaDB already has data; rn-huntarr.db is not used" (DB-10)
  4. db.Seed(): seed missing settings rows (CFG-02)
```

`Initialize()` is split so the seeding can run after the copy (seeding first would make the database non-empty and
the copy would never run). "Every model table" means the entity types of the model (not `__EFMigrationsHistory`).

Migrating the SQLite file in step 3 only happens when it is behind the code's schema, which is exactly what the
previous RnHuntarr version would have done on its next start; it does not change any row a user can see.

### 5.6 The copy (`Data/SqliteImport.cs`)

1. **Pre-check (DB-09):** for each string property with a max length on the MariaDB model, ask SQLite for
   `MAX(LENGTH(col))`; collect every violation; throw one error listing all of them.
2. **Begin a transaction** on MariaDB. Disable `ChangeTracker.AutoDetectChangesEnabled` for speed.
3. **For each entity type** in the model (no foreign keys exist, so order doesn't matter; sort by table name for stable
   logs): read from SQLite with `AsNoTracking()`, ordered by primary key, in pages of 1000; `AddRange` to MariaDB;
   `SaveChanges()`; `ChangeTracker.Clear()`. Implemented once as a generic `CopyTable<T>() where T : class`, called per
   entity type by reflection, so new tables are copied without touching the importer.
4. Explicit primary keys (including auto-increment `long Id`s) are inserted as they are; InnoDB moves `AUTO_INCREMENT`
   past the highest copied id by itself. P1/P3 test confirms new rows get fresh ids after a copy.
5. **Verify (DB-08):** `COUNT(*)` per table on both sides must match; otherwise throw naming the table.
6. **Commit.** Log one line: rows and tables copied, time taken, and that `rn-huntarr.db` was left as it was.
7. On any exception: roll back, log the table being copied and the error (redacted), rethrow so startup stops.
8. Either way, dispose the SQLite context and `SqliteConnection.ClearAllPools()`, so the file isn't held open.

Expected size: a few MB to a few hundred MB (history, arr_cache JSON). One transaction is fine at that size on InnoDB;
if `max_allowed_packet` bites on a large `arr_cache.json` row, the error names it and README says how to raise it.

### 5.7 Secrets (DB-11)

- `Logging.Redact` gains a pattern for `password=`/`pwd=` values (connection-string syntax), with a unit test.
- Errors from DB-02/03/04 are written by RnHuntarr from the parsed builder (host, port, database, user), never by
  echoing the connection string or a provider exception message that contains it.

### 5.8 What does not change

- All queries, `ExecuteUpdateAsync`/`ExecuteDeleteAsync`, the encoder's single-statement claim (ENC-15), auth, the
  hunt engine: they go through EF and are provider-neutral. The ones that may behave differently are exercised by
  running the full suite on MariaDB (P4), not reviewed by hand.
- `HuntHarness` (in-memory SQLite) stays on SQLite in every run. Tests that look at `rn-huntarr.db` directly check
  the engine (P4: `DatabaseTests` expects no file on MariaDB); tests about SQLite or the copy set `DB_ENGINE` themselves.

## 6. Code inventory (checked while writing this spec)

- Single registration point: `Program.cs` `AddDbContext<HuntarrDb>(o => o.UseSqlite(...))`; single init point:
  `Program.cs` → `HuntarrDb.Initialize()` (migrate + seed).
- 41 SQLite migrations; two hand-written SQL fix-ups (`SabnzbdPrimary`, `InstancePrimary`), both SQLite-quoted.
- No foreign keys in the model; no `FromSql`/`ExecuteSql`/`EF.Functions` in app code.
- Case-sensitivity-dependent queries exist (`Encoder.Enqueue` path matching); `HistoryEndpoints` search lower-cases
  both sides, so it works with any collation.
- Value converters: every `DateTime` is tagged UTC on read; `ArrApp` stored as lower-case text.
- `Instance.DeletedAt` is the only `DateTimeOffset`.
- Tests: `TestApp` (real host, temp `CONFIG_DIR`) is used by almost every test; Testcontainers 4.17 is already
  referenced; CI already has an opt-in Docker job (`RNH_INTEGRATION`).

## 7. Testing

- **Gated MariaDB fixture:** `Testcontainers.MariaDb` 4.17.0 starts `mariadb:11.4` once per test run (xUnit collection
  fixture). Tests needing it run only when `RNH_MARIADB=1` (like `RNH_INTEGRATION`), so a plain `dotnet test` stays fast
  and needs no Docker. `RNH_MARIADB_IMAGE` can override the image (`mariadb:10.11` for the second LTS).
- **Per-app database:** with `RNH_TEST_DB=mariadb`, `TestApp` sets `DB_ENGINE=mariadb` and a connection string whose
  database name is derived from `ConfigDir` (`rnh_` + 16 hex chars of its hash), so restart tests that reuse a
  `ConfigDir` reuse the database. The database is dropped on dispose unless `KeepConfigDir`.
- **Speed:** the test server keeps its data in memory (tmpfs) and never flushes to disk. Each test database is a copy
  of a template migrated once per run (`MariaDb.Clone`), as each SQLite test app starts from a copy of a migrated
  file; applying every migration per app was most of the run.
- **CI:** a `mariadb` job runs `dotnet test` with `RNH_MARIADB=1 RNH_TEST_DB=mariadb`, once per image in a matrix
  (`mariadb:10.11`, `mariadb:11.4`).
- **Unit tests (no Docker):** engine/connection-string validation (DB-02), redaction (DB-11), `HasPendingModelChanges`
  for both contexts (DB-13), the §5.4 lengths exist on the MariaDB model.

## 8. Risks and notes

| Risk | Mitigation |
|------|------------|
| Oracle's provider misbehaves on MariaDB (it targets MySQL). | P1 is a go/no-go spike before any other work. If it fails, stop and decide: wait for Pomelo 10, or ship MySQL-only. |
| A query whose result differs on MariaDB (collation, NULL ordering, `Skip/Take` without `OrderBy`, `GroupBy` translation). | `utf8mb4_bin` (D6); the whole suite on MariaDB (P4); fix in shared code, not with provider checks. |
| Someone forgets the MariaDB migration. | DB-13 test fails CI. |
| User turns MariaDB off, works on SQLite, turns it back on: MariaDB is non-empty, so the SQLite changes are not copied. | Documented in README (D4): to copy again, drop and recreate the MariaDB database. |
| `max_allowed_packet` too small for large cache rows. | Clear error (DB-08) and README note. |
| GPL-2.0 + FOSS-exception licence of the provider. | Allowed for MIT projects by the exception; mention in README third-party notes. |

Decisions and deviations made while building go here.

- **P1: go** (2026-12-17). `MySql.EntityFrameworkCore` 10.0.12 works on MariaDB 10.11.x and 11.4.13 once worked around:
  every entity round-trips with all values intact (unicode and emoji, µs `DateTime` still UTC, JSON lists, 5 MB cache
  rows), `list.Contains` (JSON_TABLE), case-sensitive `=`, matched-row counts from `ExecuteUpdateAsync` and identity
  after explicit ids behave as on SQLite. Workarounds, all in `Data/MariaDbHuntarrDb.cs`:
  - Migration lock: the provider runs `GET_LOCK('__EFMigrationsLock',-1)` and reads a BIGINT; MariaDB answers a
    negative timeout with NULL and any answer as INT (even through `CAST … AS SIGNED`). A command interceptor rewrites it
    to `COALESCE(GET_LOCK(…,31536000),0) + 9223372036854775807 * 0`. **Every MariaDB context must be configured with
    `UseMariaDb(...)`**, never `UseMySQL` directly.
  - No explicit charset on the model or tables: the provider's migration generator then emits calls to its own
    internal/unimported `MySQL*BuilderExtensions`, which don't compile. The `utf8mb4_bin` collation sets the charset.
  - The four converters in §5.4.
- Removing a MariaDB migration with `dotnet ef migrations remove` needs a reachable server (it checks whether it was
  applied); before it is committed, deleting its three files is simpler.
- **P2** (2026-12-17): settings live in `DatabaseConfig` (`Data/DatabaseConfig.cs`), registered as a singleton and
  read by `/api/system/info`.
  - RnHuntarr creates a missing database itself (`CREATE DATABASE … CHARACTER SET utf8mb4 COLLATE utf8mb4_bin`) before
    migrating, rather than letting the provider create it with the server's default charset (latin1 on 10.11). If the
    user may not, the error gives the `CREATE DATABASE` and `GRANT` to run.
  - Wrong credentials (MariaDB errors 1044/1045) stop startup at once instead of after the 60 s wait.
  - A bad setting stops startup with a `DatabaseConfigException`, thrown before the host and its logging exist, so
    it shows as the unhandled exception in the container log (message first, no password).
  - `HuntarrDb.Initialize()` stays (Migrate + Seed) for the tests that use it; the app calls the two halves.
- **P3** (2026-12-17): `Data/SqliteImport.cs`, called from `DatabaseConfig.Migrate` after MariaDB is migrated.
  - The SQLite file is migrated only when it has pending migrations: EF 10's migration lock writes to the file even
    when there is nothing to apply, and D4 promises the file is left as it was (a test compares its SHA-256).
  - Copy failures (and DB-09's length check) surface as `DatabaseConfigException` naming the table, like P2's errors.
  - Copied `DateTime`s lose their sub-microsecond ticks (§5.4); nothing compares them that finely.
- **P4** (2026-12-17): the whole suite runs on MariaDB (`RNH_TEST_DB=mariadb`). Differences found and fixed:
  - `ExecuteDelete` was broken on MariaDB: the provider writes `DELETE FROM `t` AS `x` …`, and MariaDB takes no alias
    in a single-table DELETE. The interceptor (now `SqlFixes`) rewrites it to `DELETE `x` FROM `t` AS `x` …`, which
    both servers accept. The smoke test covers it.
  - The provider's migration lock name is the same for every database, so installs sharing a MariaDB server waited
    for each other's migrations at startup. The interceptor makes it one lock per database
    (`CONCAT('__EFMigrationsLock_', MD5(DATABASE()))`).
  - No other query differed. Two cache tests assumed the cache read before a fetch completes synchronously (true
    on SQLite only); they now wait for the fetch to start. The shutdown test times the cancellation, not the drop
    of the test's database.
  - Test fixes found on the way: xUnit 2 never calls `IAsyncDisposable` on a test class, so no class-owned
    `TestApp` was ever disposed (on SQLite this only left temp folders behind). Test classes use `IAsyncLifetime`.
    `MariaDb.Drop` kills a test database's leftover connections before dropping it, and the test server allows 2000
    connections; each `TestApp` pool holds at most 10.

## 9. Review log

Three review passes over this spec against the code before splitting it up. Gaps found and closed:

1. *Seeding vs. the copy:* `Initialize()` seeds settings rows, which would make MariaDB non-empty before the copy →
   split seeding out, run it after the copy (§5.5).
2. *Schema mismatch:* an SQLite file from an older version has an older schema than the entity model the copy reads
   with → migrate the SQLite file first (§5.5 step 3).
3. *Indexes on `longtext`:* InnoDB can't index unbounded text; four keys and one index are strings → §5.4 lengths,
   with a pre-check so nothing is truncated (DB-09).
4. *Case-sensitivity:* MariaDB's default collation is case-insensitive; path matching relies on SQLite's binary `=`
   → `utf8mb4_bin` (D6).
5. *Restart tests on MariaDB:* a fresh database per `TestApp` would break tests that restart on the same `ConfigDir`
   → derive the database name from `ConfigDir` (§7).
6. *Partial copies:* a crash mid-copy must not leave a non-empty database that blocks the retry → one transaction (DB-08).
7. *Server not up yet* in a compose stack → wait up to 60 s (DB-03).
8. *Password leaks* via provider exception messages → errors built from the parsed builder; redaction pattern (DB-11).
9. *Identity columns after the copy* → explicit ids kept; test that new rows get fresh ids (§5.6 step 4).
10. *Reserved words* (`primary`, `key`, `user`) in hand-written SQL → convention in §5.3; EF-generated SQL quotes them.
11. *SQLite-only tests* (in-memory `HuntHarness`, direct file access) → skipped on the MariaDB run (§5.8).
12. *No EF 10 Pomelo* → provider choice D2 and the P1 gate.
13. *Row counts from updates:* MySQL connectors can report affected instead of matched rows, which would change what
    `ExecuteUpdateAsync` returns compared with SQLite → force `UseAffectedRows=false` (§5.1).
14. *EF 10 primitive collections:* `ids.Contains(j.TrackFileId)` is sent as a JSON parameter; MariaDB needs
    `JSON_TABLE` (10.6+) → minimum 10.11 LTS, and the P1 smoke test covers it.
15. *SQLite file left open* after the copy on Windows → clear the SQLite pools (§5.6 step 8).
16. *Where DB-12 shows* → the existing Settings info line, not a new page.

## 10. Parts

Each part is one or two commits on `feature/mariadb`, leaves `main`'s behaviour unchanged for SQLite users, and ends
with `dotnet build` (no warnings) and `dotnet test` green (plus `RNH_MARIADB=1` tests where the part adds them).

| Part | Delivers | Done when | Status |
|------|----------|-----------|--------|
| **P1** Provider spike + MariaDB model | `MySql.EntityFrameworkCore` package; `HuntarrDb` unsealed with the protected ctor; `MariaDbHuntarrDb` with §5.4; design-time factory; `Data/Migrations/MariaDb/…_Initial`; `Testcontainers.MariaDb` fixture gated by `RNH_MARIADB`; one gated smoke test: migrate an empty MariaDB, insert/read/update/delete one row of **every** entity (incl. a Guid, a `DateTime` that round-trips with the same value to the µs and `Kind = Utc`, a `DateTimeOffset`, an `ArrApp`, a 5 MB `arr_cache.json`), one `ExecuteUpdateAsync` whose returned count is checked, a `list.Contains(column)` query (EF 10 sends the list as JSON; MariaDB needs `JSON_TABLE`, 10.6+), one case-sensitive string lookup; `HasPendingModelChanges` test for both contexts (DB-13 part). | Smoke test green on `mariadb:11.4` and `10.11`; §5.4 types/lengths confirmed or corrected in this spec; **go/no-go recorded in §8**. | done |
| **P2** Config, startup, fresh install | `DB_ENGINE` / `DB_CONNECTION_STRING` parsing and validation; wait-for-server; `Initialize()` split into migrate + seed; MariaDB registration; `password=` redaction; `database` in `/api/system/info` + UI. No copy yet: MariaDB starts empty. | Unit tests for DB-02 and DB-11; gated test: `TestApp` with `DB_ENGINE=mariadb` starts, runs setup, saves settings, restarts on the same database and keeps them; DB-12 shown in UI. | done |
| **P3** SQLite → MariaDB copy | `Data/SqliteImport.cs` (§5.6) wired into §5.5 step 3; pre-check; count verification; logging. | Gated tests: an SQLite file with rows in every table (incl. unicode, nulls, max-length values, ids with gaps) copies exactly, table by table; new rows get fresh ids; second start doesn't copy; non-empty target is left alone and the info line logged; an over-long value refuses the copy with the right message; a failure injected mid-copy leaves MariaDB empty and the next start succeeds; the SQLite file's bytes are unchanged after a copy from an up-to-date file. | done |
| **P4** Full suite on MariaDB + CI | `RNH_TEST_DB=mariadb` mode in `TestApp` (§7); SQLite-only tests skipped in that mode; CI `mariadb` job (matrix 10.11 / 11.4); every behavioural difference found is fixed in shared code and noted in §8. | Whole suite green on both images locally or in CI. | done |
| **P5** Docs and conventions | README "Using MariaDB" (create database + user SQL with `utf8mb4_bin`, the two variables, the one-way copy, how to copy again, `max_allowed_packet`, licence note); commented `mariadb` service in `docker-compose.yml`; `docs/SPEC.md` §27 summarising DB-01..13; two-migrations rule in `docs/PLAN.md` Conventions and `CONTRIBUTING.md`. | Docs reviewed against the final behaviour; spec status set to **done**. | done |

P1 must be done first (it can stop the whole plan). P2 → P3 in order. P4 can start once P2 is done and run alongside
P3. P5 last.

## 11. Definition of done (whole feature)

- A user with an existing SQLite install adds the two variables, restarts, and finds every setting, instance, user,
  history entry, schedule, like, saved queue, encode job and cache entry in MariaDB; RnHuntarr works as before.
- A user without the variables sees no change at all.
- `rn-huntarr.db` is untouched by the copy; turning MariaDB off returns to it.
- CI runs the full suite on SQLite and on MariaDB 10.11 and 11.4.

## 12. Kick-off / pick-up prompt

Paste the block below into a new Claude Code session at the repo root. It is safe to reuse: it works out where things
stand from the branch and §10. Optionally append `Part: P3` to force a part.

```text
You are adding optional MariaDB storage to rn-huntarr (.NET 10 backend in src/RnHuntarr, EF Core 10, Svelte 5 UI in
ui/). SQLite stays the default; with DB_ENGINE=mariadb and DB_CONNECTION_STRING set, the app migrates an empty
MariaDB database, copies all SQLite data into it once, and uses MariaDB from then on.

Sources of truth, read them first:
- docs/DATABASE.md: the spec: decisions (§2), requirements DB-01..13 (§4), design (§5), testing (§7), risks and
  decisions log (§8), the parts table (§10).
- docs/SPEC.md and docs/PLAN.md "Conventions": existing requirement IDs and house rules still apply.

Work out where we are:
1. All work happens on the branch `feature/mariadb`. Check it out (create it from main only if it doesn't exist).
   Run `git status`, `git log --oneline -15` and `git diff main...HEAD --stat`.
2. Read §10. Resume a part marked `doing`; otherwise take the first `todo` part whose prerequisites are done (or the
   one I name). P1 is a go/no-go gate: if it was recorded as no-go in §8, stop and tell me.
3. Tell me in 2-3 lines which part you're on, what it delivers, and anything in the spec that looks wrong against the
   code as it is now. If something is genuinely ambiguous, ask before coding.

Do the part:
- Set it to `doing` in §10. Implement only that part; note anything else you find in §8 instead.
- SQLite users must see no change: the existing SQLite migrations are never edited, and `dotnet test` without any
  RNH_* variables must stay green and Docker-free.
- MariaDB tests use the Testcontainers fixture and run only with RNH_MARIADB=1 (Docker must be running). Run them
  for the parts that add them, on mariadb:11.4 and mariadb:10.11 (RNH_MARIADB_IMAGE).
- Any model change needs both migrations (spec §5.3). Never log or return the connection string or its password.
- Verify: `dotnet build` (no warnings), `dotnet test`, the gated MariaDB tests, and `npm run build` in ui/ when the UI
  changed.

Finish:
- Set the part to `done` in §10 and record decisions or deviations in §8 (and correct the spec where the code proved
  it wrong).
- Commit on `feature/mariadb` citing DB IDs. Do not bump the version, push or merge.
- Report what was built, how it was verified, anything skipped or risky, and the next part. Then stop and ask
  whether to continue.
```
