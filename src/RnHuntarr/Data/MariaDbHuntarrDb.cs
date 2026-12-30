using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;
using System.Text.Json;

namespace RnHuntarr.Data;

/// <summary>
/// DB-02: <see cref="HuntarrDb"/> on MariaDB, with its own migration set (Data/Migrations/MariaDb, DB-04). Adds what
/// MariaDB needs on top of the shared model: utf8mb4 with binary collation everywhere (DB-05, SQLite's exact
/// <c>=</c> and ordering) and a length on every string that is part of a key or index (DB-06).
/// </summary>
public sealed class MariaDbHuntarrDb(DbContextOptions<MariaDbHuntarrDb> options) : HuntarrDb(options)
{
    public const string Collation = "utf8mb4_bin";

    /// <summary>DB-06: InnoDB can't index unbounded text. Checked against what writes them (docs/DATABASE.md §5.4).</summary>
    public static readonly IReadOnlyDictionary<(Type Entity, string Property), int> KeyLengths = new Dictionary<(Type, string), int>
    {
        [(typeof(AppDefaults), nameof(Data.AppDefaults.App))] = 16,
        [(typeof(SearchedEntity), nameof(SearchedEntity.EntityType))] = 32,
        [(typeof(SearchedEntity), nameof(SearchedEntity.EntityKey))] = 255,
        [(typeof(HuntSkip), nameof(HuntSkip.EntityType))] = 32,
        [(typeof(HuntSkip), nameof(HuntSkip.EntityKey))] = 255,
        [(typeof(ArrCacheEntry), nameof(ArrCacheEntry.Key))] = 255, // "movie/42", "tracks/artist/7"
        [(typeof(HealthHidden), nameof(Data.HealthHidden.Key))] = 255, // a SHA-256 in hex: 64
        [(typeof(ProwlarrGrab), nameof(ProwlarrGrab.Title))] = 700, // release names
        [(typeof(MediaRequest), nameof(MediaRequest.Mbid))] = 36, // a guid
        [(typeof(User), nameof(User.Username))] = 64,
        [(typeof(User), nameof(User.Role))] = 16,
    };

    protected override void OnModelCreating(ModelBuilder b)
    {
        // The Oracle provider has no primitive collections: store List<string> as the same JSON text SQLite holds.
        // First, so the shared model snake-cases these columns like the rest.
        foreach (var (type, name) in new[] { (typeof(GeneralSettings), nameof(Data.GeneralSettings.TrustedProxies)),
                     (typeof(Schedule), nameof(Schedule.Days)), (typeof(NotificationTarget), nameof(NotificationTarget.Events)) })
            b.Entity(type).Property(typeof(List<string>), name).HasConversion(new ValueConverter<List<string>, string>(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new()),
                new ValueComparer<List<string>>((x, y) => x!.SequenceEqual(y!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s)), v => v.ToList()));
        b.Ignore<List<string>>(); // discovered as an entity before the lines above made them properties
        base.OnModelCreating(b);
        MySQLModelBuilderExtensions.UseCollation(b, Collation);
        foreach (var entity in b.Model.GetEntityTypes().ToList())
        {
            // Collation only (here and on the model): utf8mb4_bin implies utf8mb4, and a charset makes the provider generate
            // migration code that calls its extension classes without importing them (or internal ones): it doesn't compile.
            b.Entity(entity.ClrType).ForMySQLHasCollation(Collation);
            foreach (var p in entity.GetProperties())
            {
                if (KeyLengths.TryGetValue((entity.ClrType, p.Name), out var max)) p.SetMaxLength(max);
                // The provider stores DateTimeOffset to the whole second; stored as a UTC DateTime it keeps microseconds.
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset))
                    p.SetValueConverter(new ValueConverter<DateTimeOffset, DateTime>(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc))));
                // It reads time and date columns back as TimeSpan and DateTime, and can't make a TimeOnly or DateOnly of them.
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(TimeOnly))
                    p.SetValueConverter(new ValueConverter<TimeOnly, TimeSpan>(v => v.ToTimeSpan(), v => TimeOnly.FromTimeSpan(v)));
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateOnly))
                {
                    p.SetValueConverter(new ValueConverter<DateOnly, DateTime>(v => v.ToDateTime(TimeOnly.MinValue), v => DateOnly.FromDateTime(v)));
                    p.SetColumnType("date");
                }
            }
        }
    }
}

public static partial class MariaDbOptions
{
    /// <summary>
    /// The Oracle provider, made to work on MariaDB: every MariaDB context is configured through this. The connection
    /// talks utf8mb4 (emoji survive) and counts matched rows, as SQLite does (DB-05, docs/DATABASE.md §5.1).
    /// </summary>
    public static T UseMariaDb<T>(this T o, string connectionString) where T : DbContextOptionsBuilder
    {
        var b = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(connectionString) { CharacterSet = "utf8mb4", UseAffectedRows = false };
        // DB-15: the connector's 30 s is for a whole answer, and a big library's lists take longer from a busy disk. Another value is the user's own.
        if (b.DefaultCommandTimeout == 30) b.DefaultCommandTimeout = 180;
        o.UseMySQL(b.ConnectionString)
            .AddInterceptors(SqlFixes.Instance);
        return o;
    }

    /// <summary>
    /// SQL the provider writes for MySQL that MariaDB rejects, rewritten before it is sent:
    /// <list type="bullet">
    /// <item>The migration lock, <c>GET_LOCK(…, -1)</c>: MySQL's "wait forever", read as a BIGINT. MariaDB answers a
    /// negative timeout with NULL, and any answer as an INT (even through CAST … AS SIGNED). A year is forever enough;
    /// NULL becomes 0 ("not locked"); adding a BIGINT zero makes it a BIGINT. Its name is the same for every database,
    /// so installs sharing a server would wait for each other's migrations: it is made one per database.</item>
    /// <item><c>ExecuteDelete</c>'s <c>DELETE FROM `t` AS `x` …</c>: MariaDB takes no alias in a single-table DELETE, so
    /// it becomes the multi-table form <c>DELETE `x` FROM `t` AS `x` …</c>, which both accept.</item>
    /// </list>
    /// </summary>
    private sealed partial class SqlFixes : DbCommandInterceptor
    {
        public static readonly SqlFixes Instance = new();
        private const string Lock = "'__EFMigrationsLock'", LockOfThisDatabase = "CONCAT('__EFMigrationsLock_', MD5(DATABASE()))"; // names are at most 64 characters
        private const string Forever = "GET_LOCK('__EFMigrationsLock',-1)", Year = "COALESCE(GET_LOCK('__EFMigrationsLock',31536000), 0) + 9223372036854775807 * 0";

        [System.Text.RegularExpressions.GeneratedRegex(@"^DELETE FROM (`[^`]+`) AS (`[^`]+`)", System.Text.RegularExpressions.RegexOptions.Multiline)]
        private static partial System.Text.RegularExpressions.Regex AliasedDelete();

        /// <summary>
        /// DB-15: the connector's own time limit loses what it had just read when it runs out, and then waits forever for the rest: that query,
        /// or the next one on its pooled connection. So the server is asked to stop the query first, which ends its answer properly.
        /// </summary>
        private sealed class Limit : IDisposable
        {
            private const int Backstop = 60; // the connector's limit still counts when the server can't be reached to stop it
            private readonly Lock _gate = new();
            private readonly Timer _timer;
            private bool _over;

            public Limit(DbCommand c)
            {
                var after = TimeSpan.FromSeconds(c.CommandTimeout);
                c.CommandTimeout += Backstop;
                _timer = new(_ => { lock (_gate) if (!_over) try { c.Cancel(); } catch (Exception) { } }); // on a thread of the pool, where it would end RnHuntarr
                _timer.Change(after, Timeout.InfiniteTimeSpan);
            }

            /// <summary>Waits for a stop that is under way, so that it can't hit the connection's next query.</summary>
            public void Dispose()
            {
                lock (_gate) _over = true;
                _timer.Dispose();
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DbCommand, Limit> Limits = [];
        private static void Over(DbCommand c)
        {
            if (Limits.TryGetValue(c, out var limit)) limit.Dispose();
            Limits.Remove(c);
        }

        private static void Fix(DbCommand c)
        {
            Over(c);
            if (c.CommandTimeout > 0) Limits.Add(c, new(c)); // 0: no limit
            if (c.CommandText.Contains(Lock, StringComparison.Ordinal))
                c.CommandText = c.CommandText.Replace(Forever, Year, StringComparison.Ordinal).Replace(Lock, LockOfThisDatabase, StringComparison.Ordinal);
            if (c.CommandText.Contains("DELETE FROM", StringComparison.Ordinal)) c.CommandText = AliasedDelete().Replace(c.CommandText, "DELETE $2 FROM $1 AS $2");
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand c, CommandEventData e, InterceptionResult<object> r) { Fix(c); return r; }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r,
            CancellationToken ct = default) { Fix(c); return ValueTask.FromResult(r); }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) { Fix(c); return r; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r,
            CancellationToken ct = default) { Fix(c); return ValueTask.FromResult(r); }
        public override InterceptionResult<int> NonQueryExecuting(DbCommand c, CommandEventData e, InterceptionResult<int> r) { Fix(c); return r; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r,
            CancellationToken ct = default) { Fix(c); return ValueTask.FromResult(r); }

        public override object? ScalarExecuted(DbCommand c, CommandExecutedEventData e, object? r) { Over(c); return r; }
        public override ValueTask<object?> ScalarExecutedAsync(DbCommand c, CommandExecutedEventData e, object? r, CancellationToken ct = default) { Over(c); return ValueTask.FromResult(r); }
        public override int NonQueryExecuted(DbCommand c, CommandExecutedEventData e, int r) { Over(c); return r; }
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand c, CommandExecutedEventData e, int r, CancellationToken ct = default) { Over(c); return ValueTask.FromResult(r); }
        public override void CommandFailed(DbCommand c, CommandErrorEventData e) => Over(c);
        public override Task CommandFailedAsync(DbCommand c, CommandErrorEventData e, CancellationToken ct = default) { Over(c); return Task.CompletedTask; }
        public override void CommandCanceled(DbCommand c, CommandEndEventData e) => Over(c);
        public override Task CommandCanceledAsync(DbCommand c, CommandEndEventData e, CancellationToken ct = default) { Over(c); return Task.CompletedTask; }

        /// <summary>DB-15: names a query whose answer took long to read, also when that failed: EF's own error doesn't say which it was.</summary>
        public override InterceptionResult DataReaderDisposing(DbCommand c, DataReaderDisposingEventData e, InterceptionResult r)
        {
            Over(c); // its answer is read, so not before
            if (e.Duration > Slow) e.Context?.GetService<ILoggerFactory>().CreateLogger("RnHuntarr.Data.SlowQuery") // without its parameters: they may be private
                .LogWarning("Reading the answer of this query took {Seconds:0} s, {Rows} rows: {Sql}", e.Duration.TotalSeconds, e.ReadCount, c.CommandText);
            return r;
        }
    }

    /// <summary>From how long on a query is named; tests lower it.</summary>
    public static TimeSpan Slow { get; set; } = TimeSpan.FromSeconds(20);
}

/// <summary>For <c>dotnet ef migrations add X --context MariaDbHuntarrDb</c>: no server is contacted.</summary>
public sealed class MariaDbDesignFactory : IDesignTimeDbContextFactory<MariaDbHuntarrDb>
{
    public MariaDbHuntarrDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb("Server=localhost;Database=rnhuntarr").Options);
}

/// <summary>For <c>--context HuntarrDb</c>: without its own, the tools take the MariaDB factory above, whose context is one too.</summary>
public sealed class SqliteDesignFactory : IDesignTimeDbContextFactory<HuntarrDb>
{
    public HuntarrDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite("Data Source=design.db").Options);
}
