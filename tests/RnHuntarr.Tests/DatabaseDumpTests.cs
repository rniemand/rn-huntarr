using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>OPS-17, OPS-14: the data in a backup, there and back.</summary>
public sealed class DatabaseDumpTests : IAsyncLifetime
{
    private readonly List<string> _databases = [];

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() { foreach (var name in _databases) await MariaDb.Drop(name); }

    /// <summary>A migrated, empty database, or one that isn't there yet.</summary>
    private async Task<MariaDbHuntarrDb> Database(bool migrated = true)
    {
        var name = $"rnh_dump_{Guid.NewGuid():N}";
        _databases.Add(name);
        if (migrated) await MariaDb.Clone(name);
        return new(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(await MariaDb.ConnectionString(name, maxPool: 10)).Options);
    }

    private static MemoryStream Dump(HuntarrDb db, MemoryStream? to = null)
    {
        to ??= new();
        using (var zip = new ZipArchive(to, ZipArchiveMode.Create, leaveOpen: true)) DatabaseDump.Write(db, zip);
        return to;
    }

    private static void Load(MemoryStream dump, HuntarrDb db)
    {
        using var zip = new ZipArchive(dump, ZipArchiveMode.Read, leaveOpen: true);
        DatabaseDump.Load(zip, db);
    }

    private static async Task<HuntarrDb> Filled(HuntarrDb db)
    {
        foreach (var type in db.Model.GetEntityTypes()) db.AddRange(MariaDbTests.Sample(type), MariaDbTests.Sample(type, 1));
        await db.SaveChangesAsync();
        return db;
    }

    /// <summary>Every row of every table is the same in both; returns how many there are.</summary>
    private static async Task<int> AssertSame(HuntarrDb a, HuntarrDb b)
    {
        var total = 0;
        foreach (var type in a.Model.GetEntityTypes())
        {
            async Task<List<object>> Rows(HuntarrDb db) => [.. (await MariaDbTests.Query(db, type.ClrType))
                .OrderBy(r => string.Join("|", type.FindPrimaryKey()!.Properties.Select(p => p.PropertyInfo!.GetValue(r))), StringComparer.Ordinal)];
            var (from, to) = (await Rows(a), await Rows(b));
            Assert.Equal((type.GetTableName(), from.Count), (type.GetTableName(), to.Count));
            for (var i = 0; i < from.Count; i++) MariaDbTests.AssertSame(type, from[i], to[i]);
            total += from.Count;
        }
        return total;
    }

    [Fact]
    public async Task Every_row_comes_back_in_place_of_what_was_there_and_ids_go_on()
    {
        await using var from = await Filled(await Database());
        await using var to = await Database();
        to.History.Add(new() { Id = 5000, Timestamp = DateTime.UtcNow, DisplayName = "goes" });
        await to.SaveChangesAsync();
        to.ChangeTracker.Clear();
        await to.Database.ExecuteSqlRawAsync("CREATE TABLE somebody_elses (id INT PRIMARY KEY); INSERT INTO somebody_elses VALUES (7)");

        Load(Dump(from), to);

        Assert.Equal(2 * from.Model.GetEntityTypes().Count(), await AssertSame(from, to));
        Assert.Equal(7, await to.Database.SqlQueryRaw<int>("SELECT id AS Value FROM somebody_elses").SingleAsync());
        var next = new HistoryEntry { Timestamp = DateTime.UtcNow };
        to.History.Add(next);
        await to.SaveChangesAsync();
        Assert.Equal(await from.History.MaxAsync(h => h.Id) + 1, next.Id);
        Dump(to); // leaves that table out
    }

    [Fact]
    public async Task More_rows_than_one_insert_takes()
    {
        await using var from = await Database();
        from.History.AddRange(Enumerable.Range(1, 1001).Select(i => new HistoryEntry { Timestamp = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), DisplayName = $"Item {i}" }));
        foreach (var size in new[] { 10, 3_000_000, 700_000, 700_000, 10 }) // one alone is more than an insert should be
            from.ArrCache.Add(new() { InstanceId = Guid.NewGuid(), Key = "movies", Json = new string('ü', size) });
        await from.SaveChangesAsync();
        await using var to = await Database();

        Load(Dump(from), to);

        Assert.Equal(1006, await AssertSame(from, to));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)] // from the first migration
    public async Task One_of_an_older_version_is_loaded_and_migrated_up(int behind)
    {
        await using var from = await Database(migrated: false);
        var migrations = from.Database.GetMigrations().ToList();
        var at = migrations[^(Math.Min(behind, migrations.Count - 1) + 1)];
        await from.Database.MigrateAsync(at);
        var assembly = from.GetService<IMigrationsAssembly>();
        var tables = assembly.CreateMigration(assembly.Migrations[at], from.Database.ProviderName!).TargetModel.GetEntityTypes().ToList();
        foreach (var table in tables) // the model of that time has no classes to make rows of
        {
            var columns = table.GetProperties().ToList();
#pragma warning disable EF1002 // the names are the model's
            await from.Database.ExecuteSqlRawAsync($"INSERT INTO `{table.GetTableName()}` ({string.Join(", ", columns.Select(c => $"`{c.GetColumnName()}`"))}) VALUES ({string.Join(", ", columns.Select((_, i) => $"{{{i}}}"))})",
                columns.Select(Sample));
#pragma warning restore EF1002
        }

        var dump = Dump(from);
        await using var to = await Database();
        Load(dump, to);

        await from.Database.MigrateAsync(); // the update itself has to do the same to those rows
        Assert.Empty(await to.Database.GetPendingMigrationsAsync());
        Assert.InRange(await AssertSame(from, to), tables.Count - 1, int.MaxValue); // a migration may drop a table or empty one

        static object Sample(IProperty p) => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) switch
        {
            var t when t == typeof(string) => p.GetColumnName() switch { "app" => "radarr", "role" => "user", "days" or "events" or "trusted_proxies" => "[]", _ => "é😀" },
            var t when t == typeof(Guid) => Guid.NewGuid(),
            var t when t == typeof(int) || t == typeof(long) => 1,
            var t when t == typeof(bool) => true,
            var t when t == typeof(double) => 1.5,
            var t when t == typeof(TimeSpan) => new TimeSpan(22, 30, 15),
            var t when t == typeof(DateTime) => new DateTime(2026, 12, 17, 13, 45, 12).AddTicks(1234560),
            var t => throw new InvalidOperationException($"No sample for {t}"),
        };
    }

    private sealed class Watched(Action first) : MemoryStream
    {
        private Action? _first = first;
        public override void Write(byte[] buffer, int offset, int count) { Interlocked.Exchange(ref _first, null)?.Invoke(); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Interlocked.Exchange(ref _first, null)?.Invoke(); base.Write(buffer); }
    }

    [Fact]
    public async Task Holds_one_moment_while_the_app_writes()
    {
        await using var from = await Filled(await Database());
        await using var app = new MariaDbHuntarrDb(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(from.Database.GetConnectionString()!).Options);
        var added = false;
        var dump = Dump(from, new Watched(() => // the first table has been read by now, and the last one, user, not yet
        {
            app.Users.Add(new() { Username = "later" });
            added = app.SaveChanges() == 1;
        }));
        await using var to = await Database();
        Load(dump, to);
        Assert.True(added);
        Assert.Equal((3, 2), (await from.Users.CountAsync(), await to.Users.CountAsync()));
    }

    [Fact]
    public async Task A_database_of_a_newer_version_is_not_written()
    {
        await using var db = await Database();
        await db.Database.ExecuteSqlRawAsync("INSERT INTO `__EFMigrationsHistory` VALUES ('29990101000000_Later', '99')");
        Assert.Contains("isn't one that this version knows", Assert.Throws<InvalidOperationException>(() => Dump(db)).Message);
    }

    [Fact]
    public async Task A_load_that_was_cut_short_can_be_done_again()
    {
        await using var from = await Filled(await Database());
        await using var to = await Database();
        var good = Dump(from);
        var bad = Changed(good, "data/user.jsonl", text => text.Replace("2026-12-17 13:45:12.123456", "not a date")); // the last table

        Assert.ThrowsAny<Exception>(() => Load(bad, to));
        Assert.Equal(0, await to.History.CountAsync()); // the tables are there, and none has rows
        await to.Database.ExecuteSqlRawAsync("DROP TABLE `__EFMigrationsHistory`, `history`"); // cut short while dropping them
        Load(good, to);

        await AssertSame(from, to);
        Assert.Empty(await to.Database.GetPendingMigrationsAsync());
    }

    /// <summary>The dump with one file changed: null in, it is a new one; null out, it goes.</summary>
    internal static MemoryStream Changed(MemoryStream dump, string file, Func<string, string?> change)
    {
        var copy = new MemoryStream();
        copy.Write(dump.ToArray());
        using var zip = new ZipArchive(copy, ZipArchiveMode.Update, leaveOpen: true);
        var text = "";
        if (zip.GetEntry(file) is { } old)
        {
            using (var reader = new StreamReader(old.Open())) text = reader.ReadToEnd();
            old.Delete();
        }
        if (change(text) is { } now) using (var writer = new StreamWriter(zip.CreateEntry(file).Open(), new UTF8Encoding(false))) writer.Write(now);
        return copy;
    }

    [Fact]
    public async Task Says_what_is_wrong_and_then_loads_nothing()
    {
        await using var from = await Filled(await Database());
        var good = Dump(from);
        using var noServer = new MariaDbDesignFactory().CreateDbContext([]);
        string? Check(MemoryStream dump) { using var zip = new ZipArchive(dump, ZipArchiveMode.Read, leaveOpen: true); return DatabaseDump.Check(zip, noServer); }
        string? With(string file, Func<string, string?> change) => Check(Changed(good, file, change));
        string? Manifest(Action<JsonObject> change) => With("manifest.json", text => { var m = JsonNode.Parse(text)!.AsObject(); change(m); return m.ToJsonString(); });
        const string history = "data/history.jsonl", newer = "This backup is from a newer version of RnHuntarr. Update RnHuntarr first.", none = "This isn't an RnHuntarr backup.";

        Assert.Null(Check(good));
        Assert.Null(With("data-protection/key-1.xml", _ => "<key/>")); // the rest of a backup

        Assert.Equal(none, With("manifest.json", _ => null));
        Assert.Equal(none, With("manifest.json", _ => "{}"));
        Assert.Contains("damaged", With("manifest.json", _ => "{"));
        Assert.Equal(newer, Manifest(m => m["format"] = 2));
        Assert.Equal(newer, Manifest(m => m["migration"] = "29990101000000_Later"));
        Assert.Contains("the tables of its version", With(history, _ => null));
        Assert.Contains("the tables of its version", With("data/x` (id INT); --.jsonl", _ => "[]"));
        Assert.Contains("the tables of its version", Manifest(m => m["tables"]!.AsObject().Remove("history")));
        Assert.Contains("history doesn't have the columns", With(history, t => t.Replace("\"display_name\"", "\"display_nam`\"")));
        Assert.Contains("history doesn't have the columns", With(history, _ => ""));
        Assert.Contains("row 3 of history", With(history, t => t + "[1]\n"));
        Assert.Contains("row 3 of history", With(history, t => t + "{}\n"));
        Assert.Contains("damaged", With(history, t => t[..^3]));
        Assert.Equal("This backup is damaged: history has 2 rows and not 3.", Manifest(m => m["tables"]!["history"] = 3));
        Assert.Contains("history has 1 rows", With(history, t => t[..(t[..^1].LastIndexOf('\n') + 1)]));

        // one letter is another one on the disk: still JSON, so only the checksum tells
        var plain = new MemoryStream();
        using (var zip = new ZipArchive(plain, ZipArchiveMode.Create, leaveOpen: true))
        using (var source = new ZipArchive(good, ZipArchiveMode.Read, leaveOpen: true))
            foreach (var e in source.Entries) { using var to = zip.CreateEntry(e.FullName, CompressionLevel.NoCompression).Open(); using var it = e.Open(); it.CopyTo(to); }
        Assert.Null(Check(plain));
        var bytes = plain.ToArray();
        bytes[bytes.AsSpan().IndexOf("back"u8)] = (byte)'p';
        Assert.Contains("isn't what was saved", Check(new MemoryStream(bytes)));

        Assert.Throws<InvalidDataException>(() => Load(new MemoryStream(bytes), from));
        Assert.Equal(2, await from.History.CountAsync());
    }
}
