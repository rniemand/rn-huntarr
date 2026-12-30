using System.Collections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RnHuntarr.Data;
using Testcontainers.MariaDb;

namespace RnHuntarr.Tests;

/// <summary>Runs only with RNH_MARIADB=1: needs Docker. RNH_MARIADB_IMAGE picks the server (default mariadb:11.4).</summary>
public sealed class MariaDbFactAttribute : FactAttribute
{
    public MariaDbFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("RNH_MARIADB") != "1") Skip = "Set RNH_MARIADB=1 to run against a MariaDB container.";
    }
}

/// <summary><see cref="MariaDbFactAttribute"/>, with data.</summary>
public sealed class MariaDbTheoryAttribute : TheoryAttribute
{
    public MariaDbTheoryAttribute() => Skip = new MariaDbFactAttribute().Skip;
}

/// <summary>One MariaDB container for the whole test run (Testcontainers' reaper removes it); each test uses its own database.</summary>
public static class MariaDb
{
    private static readonly Lazy<Task<MariaDbContainer>> Server = new(async () =>
    {
        var container = new MariaDbBuilder(Environment.GetEnvironmentVariable("RNH_MARIADB_IMAGE") is { Length: > 0 } image ? image : "mariadb:11.4")
            .WithUsername("root") // creates a database per test
            .WithTmpfsMount("/var/lib/mysql") // in memory: the data lives only as long as the run
            .WithCommand(
                "--max-connections=2000", // RNH_TEST_DB=mariadb: every TestApp keeps its own connection pool
                // Nothing here has to survive a crash: no flushing to disk, no doublewrite, no binary log.
                "--innodb-flush-log-at-trx-commit=0", "--innodb-doublewrite=0", "--skip-log-bin", "--innodb-buffer-pool-size=512M")
            .Build();
        await container.StartAsync();
        await using var c = new MySql.Data.MySqlClient.MySqlConnection(container.GetConnectionString());
        await c.OpenAsync();
        if (Convert.ToInt64(await new MySql.Data.MySqlClient.MySqlCommand("SELECT @@max_connections", c).ExecuteScalarAsync()) < 2000)
            throw new InvalidOperationException("The MariaDB container ignored --max-connections.");
        return container;
    });

    /// <summary>
    /// A connection string to a database of that name (not created yet: migrations create it). With
    /// <paramref name="maxPool"/> (every TestApp on RNH_TEST_DB=mariadb), its pool stays small: hundreds of apps' idle
    /// pools would exhaust the server. (No pooling at all exhausts Docker's port forwarding instead, and clearing pools
    /// while other tests use theirs corrupts the connector's pool list.)
    /// </summary>
    public static async Task<string> ConnectionString(string database, uint? maxPool = null)
    {
        var b = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder((await Server.Value).GetConnectionString()) { Database = database };
        if (maxPool is { } max) b.MaximumPoolSize = max;
        return b.ConnectionString;
    }

    /// <summary>
    /// Drops a test's database once its app is gone. Its pool's idle connections would stay open for minutes (hundreds
    /// of apps' would exhaust the server), and one left in a transaction would make the DROP wait for a year: so they
    /// are killed first.
    /// </summary>
    /// <summary>A database with every migration applied, made once per run, which <see cref="Clone"/> copies.</summary>
    private static readonly Lazy<Task<string>> Template = new(async () =>
    {
        const string name = "rnh_template";
        await using var db = new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(await ConnectionString(name)).Options);
        await Execute($"CREATE DATABASE IF NOT EXISTS `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin");
        await db.Database.MigrateAsync();
        return name;
    });

    /// <summary>
    /// Creates <paramref name="database"/> as a migrated, empty RnHuntarr database (unless it exists: a restart), by
    /// copying the template's tables: much faster than applying every migration for each of hundreds of apps.
    /// </summary>
    public static async Task Clone(string database)
    {
        var template = await Template.Value;
        await using var c = new MySql.Data.MySqlClient.MySqlConnection(await ConnectionString(""));
        await c.OpenAsync();
        var sql = new System.Text.StringBuilder($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;");
        await using (var r = await new MySql.Data.MySqlClient.MySqlCommand($"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{template}'", c).ExecuteReaderAsync())
            while (await r.ReadAsync()) sql.Append($"CREATE TABLE `{database}`.`{r.GetString(0)}` LIKE `{template}`.`{r.GetString(0)}`;");
        sql.Append($"INSERT INTO `{database}`.`__EFMigrationsHistory` SELECT * FROM `{template}`.`__EFMigrationsHistory`;");
        try { await new MySql.Data.MySqlClient.MySqlCommand(sql.ToString(), c).ExecuteNonQueryAsync(); }
        catch (MySql.Data.MySqlClient.MySqlException e) when (e.Number == 1007) { } // exists already: a restart on the same database
    }

    private static async Task Execute(string sql)
    {
        await using var c = new MySql.Data.MySqlClient.MySqlConnection(await ConnectionString(""));
        await c.OpenAsync();
        await new MySql.Data.MySqlClient.MySqlCommand(sql, c).ExecuteNonQueryAsync();
    }

    public static async Task Drop(string database)
    {
        await using var c = new MySql.Data.MySqlClient.MySqlConnection(await ConnectionString(""));
        await c.OpenAsync();
        var ids = new List<long>();
        await using (var r = await new MySql.Data.MySqlClient.MySqlCommand($"SELECT ID FROM information_schema.PROCESSLIST WHERE DB = '{database}'", c).ExecuteReaderAsync())
            while (await r.ReadAsync()) ids.Add(r.GetInt64(0));
        foreach (var id in ids)
            try { await new MySql.Data.MySqlClient.MySqlCommand($"KILL {id}", c).ExecuteNonQueryAsync(); }
            catch (MySql.Data.MySqlClient.MySqlException) { } // gone already
        await new MySql.Data.MySqlClient.MySqlCommand($"SET SESSION lock_wait_timeout = 30; DROP DATABASE IF EXISTS `{database}`", c).ExecuteNonQueryAsync();
    }

    public static async Task<MariaDbHuntarrDb> Fresh(string name)
    {
        var db = new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>()
            .UseMariaDb(await ConnectionString($"rnh_{name}_{Guid.NewGuid():N}"[..40])).Options);
        await db.Database.MigrateAsync();
        return db;
    }
}

public sealed class MariaDbTests
{
    [Fact]
    public void Both_contexts_have_a_migration_for_every_model_change()
    {
        using var sqlite = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite("Data Source=:memory:").Options);
        Assert.False(sqlite.Database.HasPendingModelChanges(), "Add a SQLite migration (docs/DATABASE.md §5.3).");
        using var maria = new MariaDbDesignFactory().CreateDbContext([]);
        Assert.False(maria.Database.HasPendingModelChanges(), "Add a MariaDB migration (docs/DATABASE.md §5.3).");
    }

    [Fact]
    public void Key_and_index_strings_have_a_length_on_MariaDb()
    {
        using var maria = new MariaDbDesignFactory().CreateDbContext([]);
        var unbounded = maria.Model.GetEntityTypes()
            .SelectMany(e => e.GetKeys().SelectMany(k => k.Properties).Concat(e.GetIndexes().SelectMany(i => i.Properties)))
            .Where(p => p.ClrType == typeof(string) && p.GetMaxLength() is null)
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}").Distinct();
        Assert.Empty(unbounded); // DB-06: add it to MariaDbHuntarrDb.KeyLengths
    }

    /// <summary>
    /// P1 go/no-go: every entity round-trips through MariaDB with every property intact: unicode, the longest key values,
    /// a DateTime to the µs (still UTC), DateTimeOffset, DateOnly, TimeOnly, enums, ArrApp, the JSON lists.
    /// </summary>
    [MariaDbFact]
    public async Task Every_entity_round_trips()
    {
        await using var db = await MariaDb.Fresh("roundtrip");
        var types = db.Model.GetEntityTypes().ToList();
        var rows = types.ToDictionary(t => t, t => Sample(t));
        foreach (var row in rows.Values) db.Add(row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        foreach (var (type, row) in rows)
        {
            AssertSame(type, row, Assert.Single(await Query(db, type.ClrType)));
        }
        var job = await db.EncodeJobs.SingleAsync();
        Assert.Equal(DateTimeKind.Utc, job.CreatedAt.Kind);
    }

    [Fact] // DB-15
    public void A_query_may_take_longer_than_the_connector_allows_unless_the_user_says_otherwise()
    {
        static int? Timeout(string connection) => new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(
            new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(connection).Options).Database.GetConnectionString()!).DefaultCommandTimeout is var t ? (int)t : null;
        Assert.Equal(180, Timeout("Server=x;Database=y"));
        Assert.Equal(60, Timeout("Server=x;Database=y;Default Command Timeout=60"));
    }

    [MariaDbFact] // DB-15
    public async Task A_query_that_times_out_while_its_rows_are_read_is_named_in_the_log()
    {
        var log = new ListLogger();
        var name = $"rnh_slow_{Guid.NewGuid():N}"[..40];
        await MariaDb.Clone(name);
        await using var db = new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(await MariaDb.ConnectionString(name))
            .UseLoggerFactory(LoggerFactory.Create(b => b.AddProvider(new OneLogger(log)))).Options);
        db.Database.SetCommandTimeout(2);
        MariaDbOptions.Slow = TimeSpan.FromSeconds(1);
        try { await Assert.ThrowsAnyAsync<Exception>(() => db.Database.SqlQueryRaw<string>("SELECT CONCAT(REPEAT('x', 20000), SLEEP(0.4)) AS Value FROM seq_1_to_20").ToListAsync()); }
        finally { MariaDbOptions.Slow = TimeSpan.FromSeconds(20); }
        Assert.Contains(log.Lines, l => l.Contains("Reading the answer") && l.Contains("seq_1_to_20"));
        await MariaDb.Drop(name);
    }

    [MariaDbFact] // DB-15: the connector's own limit loses what it had just read, and then that query or the next on its connection waited forever
    public async Task Queries_that_time_out_end_and_leave_their_connections_usable()
    {
        var name = $"rnh_limit_{Guid.NewGuid():N}"[..40];
        await MariaDb.Clone(name);
        var options = new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(await MariaDb.ConnectionString(name)).Options;
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            await using var db = new MariaDbHuntarrDb(options);
            db.Database.SetCommandTimeout(1);
            var slow = db.Database.SqlQueryRaw<string>("SELECT CONCAT(REPEAT('x', 20000), SLEEP(0.3)) AS Value FROM seq_1_to_20").ToListAsync();
            Assert.IsNotType<TimeoutException>(await Record.ExceptionAsync(() => slow.WaitAsync(TimeSpan.FromSeconds(20))));
            Assert.True(slow.IsFaulted);
            db.Database.SetCommandTimeout(30);
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value").SingleAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        })));
        await MariaDb.Drop(name);
    }

    private sealed class OneLogger(ILogger to) : ILoggerProvider
    {
        public ILogger CreateLogger(string category) => to;
        public void Dispose() { }
    }

    [MariaDbFact]
    public async Task Queries_behave_as_on_SQLite()
    {
        await using var db = await MariaDb.Fresh("queries");
        var instance = Guid.NewGuid();
        db.EncodeJobs.AddRange(new EncodeJob { InstanceId = instance, SourcePath = "/music/A/One.flac", TrackFileId = 1, CreatedAt = DateTime.UtcNow },
            new EncodeJob { InstanceId = instance, SourcePath = "/music/a/one.flac", TrackFileId = 2, CreatedAt = DateTime.UtcNow });
        db.ArrCache.Add(new ArrCacheEntry { InstanceId = instance, Key = "movies", Json = new string('x', 5 * 1024 * 1024) });
        await db.SaveChangesAsync();

        // D6: = is case-sensitive, like SQLite (paths).
        Assert.Equal(1, await db.EncodeJobs.CountAsync(j => j.SourcePath == "/music/A/One.flac"));
        // EF 10 sends the list as JSON (JSON_TABLE on MariaDB).
        List<string> paths = ["/music/a/one.flac", "/nope"];
        List<int> ids = [1, 2, 3];
        Assert.Equal(2, await db.EncodeJobs.CountAsync(j => paths.Contains(j.SourcePath) || ids.Contains(j.TrackFileId)));
        Assert.Equal(1, await db.EncodeJobs.CountAsync(j => paths.Contains(j.SourcePath)));
        // ENC-15's claim relies on the count of rows the update matched.
        Assert.Equal(1, await db.EncodeJobs.Where(j => j.TrackFileId == 1 && j.Status == EncodeStatus.Queued)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, EncodeStatus.Running)));
        Assert.Equal(0, await db.EncodeJobs.Where(j => j.TrackFileId == 1 && j.Status == EncodeStatus.Queued)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, EncodeStatus.Running)));
        Assert.Equal(5 * 1024 * 1024, (await db.ArrCache.AsNoTracking().SingleAsync()).Json.Length);
        // ExecuteDelete: MariaDB takes no alias in a single-table DELETE (P4).
        Assert.Equal(1, await db.EncodeJobs.Where(j => j.TrackFileId == 2).ExecuteDeleteAsync());
        Assert.Equal(1, db.ArrCache.Where(e => e.Key.StartsWith("mov")).ExecuteDelete());
        // Ordering, paging and ToLower().Contains (history search).
        Assert.Equal(["/music/A/One.flac"],
            await db.EncodeJobs.Where(j => j.SourcePath.ToLower().Contains("one")).OrderBy(j => j.SourcePath).Skip(0).Take(5).Select(j => j.SourcePath).ToListAsync());
        // §5.6 step 4: after explicit ids, new rows get the next one.
        db.History.Add(new HistoryEntry { Id = 500, Timestamp = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var next = new HistoryEntry { Timestamp = DateTime.UtcNow };
        db.History.Add(next);
        await db.SaveChangesAsync();
        Assert.Equal(501, next.Id);
    }

    /// <summary>Every mapped property of <paramref name="read"/> equals <paramref name="wrote"/>'s.</summary>
    internal static void AssertSame(Microsoft.EntityFrameworkCore.Metadata.IEntityType type, object wrote, object read)
    {
        foreach (var p in type.GetProperties().Where(p => p.PropertyInfo is not null))
            Assert.True(Same(p.PropertyInfo!.GetValue(wrote), p.PropertyInfo.GetValue(read)),
                $"{type.ClrType.Name}.{p.Name}: wrote {p.PropertyInfo.GetValue(wrote)}, read {p.PropertyInfo.GetValue(read)}");
    }

    internal static Task<List<object>> Query(DbContext db, Type type) =>
        (Task<List<object>>)typeof(MariaDbTests).GetMethod(nameof(QueryOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(type).Invoke(null, [db])!;

    private static async Task<List<object>> QueryOf<T>(DbContext db) where T : class => [.. await db.Set<T>().AsNoTracking().ToListAsync()];

    /// <summary>
    /// An entity with every mapped property set to a value that would show a lossy round trip. Variant 1 is the other
    /// extreme: nulls, short strings, a second key. Identity ids are explicit, with a gap (7, then 1000).
    /// </summary>
    internal static object Sample(Microsoft.EntityFrameworkCore.Metadata.IEntityType type, int variant = 0)
    {
        var row = Activator.CreateInstance(type.ClrType)!;
        foreach (var p in type.GetProperties().Where(p => p.PropertyInfo is { CanWrite: true }))
        {
            var t = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
            if (variant == 1 && p.IsNullable && !p.IsKey())
            {
                p.PropertyInfo!.SetValue(row, null);
                continue;
            }
            object? value = t switch
            {
                _ when t == typeof(string) && variant == 1 => $"v{variant}",
                _ when t == typeof(string) => p.GetMaxLength() is { } max ? new string('é', Math.Min(max, 300) - 2) + "😀" : "Ünïcödé 😀 'quote' \"dq\" \\ back",
                _ when t == typeof(Guid) => Guid.NewGuid(),
                _ when t == typeof(int) => p.IsPrimaryKey() ? 1 + variant : 123456 + variant,
                _ when t == typeof(long) && p.IsPrimaryKey() => variant == 0 ? 7L : 1000L,
                _ when t == typeof(long) => 9_000_000_000L,
                _ when t == typeof(bool) => true,
                _ when t == typeof(double) => 1.5,
                _ when t == typeof(DateTime) => new DateTime(2026, 12, 17, 13, 45, 12, DateTimeKind.Utc).AddTicks(1234560),
                _ when t == typeof(DateTimeOffset) => new DateTimeOffset(2026, 12, 17, 13, 45, 12, TimeSpan.Zero).AddTicks(1234560),
                _ when t == typeof(DateOnly) => new DateOnly(2026, 12, 17),
                _ when t == typeof(TimeOnly) => new TimeOnly(22, 30, 15),
                _ when t == typeof(ArrApp) => variant == 0 ? ArrApp.Radarr : ArrApp.Lidarr,
                _ when t.IsEnum => Enum.GetValues(t).GetValue(Enum.GetValues(t).Length - 1),
                _ when t == typeof(List<string>) => new List<string> { "monday", "ü" },
                _ => throw new InvalidOperationException($"No sample for {type.ClrType.Name}.{p.Name} ({t})"),
            };
            p.PropertyInfo!.SetValue(row, value);
        }
        return row;
    }

    private static bool Same(object? a, object? b) => a is IEnumerable x and not string && b is IEnumerable y
        ? x.Cast<object>().SequenceEqual(y.Cast<object>())
        : Equals(a, b);
}
