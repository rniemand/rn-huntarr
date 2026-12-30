using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace RnHuntarr.Data;

/// <summary>
/// DB-07..10: the one-time copy of rn-huntarr.db into an empty MariaDB database, every row of every table with its
/// keys, in one transaction that is only committed when every table's row count matches (docs/DATABASE.md §5.6).
/// The SQLite file is only read (and migrated first if it is behind the code).
/// </summary>
public static class SqliteImport
{
    private const int Page = 1000;

    /// <summary>True when no RnHuntarr table holds a row (DB-07: only then is anything copied).</summary>
    public static bool IsEmpty(DbContext db) => Tables(db).All(t => Count(db, t) == 0);

    /// <summary>Copies <paramref name="sqlitePath"/> into <paramref name="target"/>; throws (with nothing committed) when it can't.</summary>
    /// <param name="replace">OPS-14: what is in <paramref name="target"/> goes, in the same transaction.</param>
    public static void Copy(string sqlitePath, HuntarrDb target, ILogger log, bool replace = false)
    {
        var watch = Stopwatch.StartNew();
        var source = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={sqlitePath}").Options);
        string? table = null;
        try
        {
            if (source.Database.GetPendingMigrations().Any()) source.Database.Migrate(); // the same schema as the code reads with
            TooLong(source, target);

            log.LogInformation("Copying {Source} into MariaDB…", sqlitePath);
            var rows = 0L;
            target.ChangeTracker.AutoDetectChangesEnabled = false;
            if (replace) target.Database.SetCommandTimeout(TimeSpan.FromMinutes(30)); // emptying a big table takes longer than a query may
            using var transaction = target.Database.BeginTransaction();
            foreach (var type in Tables(target))
            {
                table = type.GetTableName();
                if (replace) EmptyOf.MakeGenericMethod(type.ClrType).Invoke(null, [target]);
                var copied = (long)CopyOf.MakeGenericMethod(type.ClrType).Invoke(null, [source, target, type])!;
                var count = Count(target, type);
                if (count != copied)
                    throw new InvalidOperationException($"{copied} rows were read but {count} are in MariaDB.");
                rows += copied;
            }
            table = null;
            transaction.Commit();
            log.LogInformation("Copied {Rows} rows in {Tables} tables from {Source} into MariaDB in {Seconds:0.0} s. {File} was left as it was.",
                rows, Tables(target).Count(), sqlitePath, watch.Elapsed.TotalSeconds, Path.GetFileName(sqlitePath));
        }
        catch (Exception e) when (e is not DatabaseConfigException)
        {
            var at = table is null ? "" : $" at table {table}";
            throw new DatabaseConfigException($"Copying {Path.GetFileName(sqlitePath)} into MariaDB failed{at}: {Logging.Redact(Innermost(e).Message)} "
                + (replace ? "Nothing in MariaDB was changed." : "Nothing was kept in MariaDB; the next start tries again."));
        }
        finally
        {
            target.ChangeTracker.Clear();
            target.ChangeTracker.AutoDetectChangesEnabled = true;
            if (replace) target.Database.SetCommandTimeout((int?)null);
            source.Dispose();
            SqliteConnection.ClearAllPools(); // don't hold the file open
        }
    }

    /// <summary>OPS-14: throws, as <see cref="Copy"/> would, when a value in the file doesn't fit MariaDB.</summary>
    public static void Check(string sqlitePath, HuntarrDb target)
    {
        using var source = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={sqlitePath};Pooling=False").Options);
        TooLong(source, target);
    }

    /// <summary>
    /// OPS-13: the other way, for a backup: every row of <paramref name="source"/>, as of one moment, into a new SQLite file. OPS-15: with the
    /// tables as they are in <paramref name="source"/>, which may be behind the code, so the rows are read without the model.
    /// </summary>
    public static void Export(HuntarrDb source, string sqlitePath)
    {
        using var moment = source.Database.BeginTransaction(System.Data.IsolationLevel.RepeatableRead); // what is written meanwhile isn't seen
        using var target = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={sqlitePath};Pooling=False").Options);
        target.Database.Migrate(SameAs(target, source));
        // MariaDB keeps both kinds of time as datetime; SQLite's text has the offset too.
        var offsets = source.Model.GetEntityTypes().SelectMany(t => t.GetProperties()
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTimeOffset)).Select(p => (t.GetTableName(), p.GetColumnName()))).ToHashSet();
        target.Database.OpenConnection();
        var (from, to) = (source.Database.GetDbConnection(), (SqliteConnection)target.Database.GetDbConnection());
        using var transaction = to.BeginTransaction();
        foreach (var table in Texts("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!' AND name NOT LIKE '!_!_EF%' ESCAPE '!'"))
        {
            var columns = Texts($"SELECT name FROM pragma_table_info('{table}')");
            using var read = from.CreateCommand();
            read.Transaction = moment.GetDbTransaction();
            read.CommandTimeout = 1800;
            read.CommandText = $"SELECT {string.Join(", ", columns.Select(c => $"`{c}`"))} FROM `{table}`";
            using var rows = read.ExecuteReader();
            using var write = to.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => $"$p{i}"))})";
            var values = columns.Select((_, i) => write.Parameters.AddWithValue($"$p{i}", DBNull.Value)).ToList();
            while (rows.Read())
            {
                for (var i = 0; i < columns.Count; i++)
                    values[i].Value = rows.GetValue(i) switch // SQLite's provider writes each kind as EF does
                    {
                        DateTime d when offsets.Contains((table, columns[i])) => new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)),
                        DateTime d when rows.GetDataTypeName(i).Equals("DATE", StringComparison.OrdinalIgnoreCase) => DateOnly.FromDateTime(d),
                        TimeSpan t => TimeOnly.FromTimeSpan(t),
                        var v => v,
                    };
                write.ExecuteNonQuery();
            }
        }
        transaction.Commit();

        List<string> Texts(string sql)
        {
            using var command = to.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var found = new List<string>();
            while (reader.Read()) found.Add(reader.GetString(0));
            return found;
        }
    }

    /// <summary>The SQLite migration with the tables that <paramref name="maria"/> has now. The two sets have grown together since MariaDB's
    /// first one, so it is as far from the end.</summary>
    private static string SameAs(HuntarrDb sqlite, HuntarrDb maria)
    {
        var (mine, theirs, applied) = (sqlite.Database.GetMigrations().ToList(), maria.Database.GetMigrations().ToList(), maria.Database.GetAppliedMigrations().ToList());
        var at = applied.Count == 0 ? -1 : theirs.IndexOf(applied[^1]);
        if (at < 0) throw new InvalidOperationException("The MariaDB database isn't one that this version knows.");
        return mine[mine.Count - theirs.Count + at];
    }

    /// <summary>The model's tables, in a stable order (there are no foreign keys, so any order works).</summary>
    private static IEnumerable<IEntityType> Tables(DbContext db) =>
        db.Model.GetEntityTypes().Where(t => t.GetTableName() is not null).OrderBy(t => t.GetTableName(), StringComparer.Ordinal);

    /// <summary>DB-09: values longer than their MariaDB column, all of them in one error; nothing is truncated.</summary>
    private static void TooLong(HuntarrDb source, HuntarrDb target)
    {
        var connection = source.Database.GetDbConnection();
        source.Database.OpenConnection();
        var problems = new List<string>();
        foreach (var type in Tables(target))
            foreach (var p in type.GetProperties().Where(p => p.GetMaxLength() is not null))
            {
                using var cmd = connection.CreateCommand();
                var column = p.GetColumnName();
                cmd.CommandText = $"SELECT MAX(LENGTH(\"{column}\")) FROM \"{type.GetTableName()}\"";
                if (cmd.ExecuteScalar() is long longest && longest > p.GetMaxLength())
                    problems.Add($"{type.GetTableName()}.{column} has a value of {longest} characters (MariaDB holds {p.GetMaxLength()})");
            }
        source.Database.CloseConnection();
        if (problems.Count > 0)
            throw new DatabaseConfigException($"rn-huntarr.db can't be copied into MariaDB: {string.Join("; ", problems)}. Nothing was copied.");
    }

    private static readonly MethodInfo CopyOf = typeof(SqliteImport).GetMethod(nameof(CopyTable), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo EmptyOf = typeof(SqliteImport).GetMethod(nameof(EmptyTable), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo CountOf = typeof(SqliteImport).GetMethod(nameof(CountTable), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static long Count(DbContext db, IEntityType type) => (long)CountOf.MakeGenericMethod(type.ClrType).Invoke(null, [db])!;
    private static int EmptyTable<T>(DbContext db) where T : class => db.Set<T>().ExecuteDelete();
    private static long CountTable<T>(DbContext db) where T : class => db.Set<T>().LongCount();

    /// <summary>One table, a page at a time in key order, ids and all.</summary>
    private static long CopyTable<T>(HuntarrDb source, HuntarrDb target, IEntityType type) where T : class
    {
        var keys = type.FindPrimaryKey()!.Properties.Select(p => p.Name).ToList();
        var ordered = source.Set<T>().AsNoTracking().OrderBy(e => EF.Property<object>(e, keys[0]));
        foreach (var k in keys.Skip(1)) ordered = ordered.ThenBy(e => EF.Property<object>(e, k));
        long copied = 0;
        for (var page = 0; ; page++)
        {
            var rows = ordered.Skip(page * Page).Take(Page).ToList();
            if (rows.Count == 0) return copied;
            target.Set<T>().AddRange(rows);
            target.SaveChanges();
            target.ChangeTracker.Clear();
            copied += rows.Count;
        }
    }

    private static Exception Innermost(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? Innermost(inner)
        : e.InnerException is { } i && e is DbUpdateException ? Innermost(i) : e;
}
