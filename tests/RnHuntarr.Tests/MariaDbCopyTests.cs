using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>DB-07..10: the one-time copy of rn-huntarr.db into an empty MariaDB database.</summary>
public sealed class MariaDbCopyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
    private readonly Lines _log = new();
    private string Sqlite => Path.Combine(_dir, "rn-huntarr.db");

    public MariaDbCopyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A seeded rn-huntarr.db in the config dir, then <paramref name="fill"/>.</summary>
    private void SqliteWith(Action<HuntarrDb> fill)
    {
        using (var db = SqliteDb())
        {
            db.Initialize();
            fill(db);
            db.SaveChanges();
        }
        SqliteConnection.ClearAllPools();
    }

    private HuntarrDb SqliteDb() => new(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={Sqlite}").Options);

    /// <summary>Two sample rows (every value, then nulls) in every table the seed left empty; sized for MariaDB's columns.</summary>
    private static void EveryTable(HuntarrDb db)
    {
        db.GeneralSettings.Single().HistoryRetentionDays = 42;
        using var maria = new MariaDbDesignFactory().CreateDbContext([]);
        foreach (var type in maria.Model.GetEntityTypes())
            if (MariaDbTests.Query(db, type.ClrType).Result.Count == 0)
                db.AddRange(MariaDbTests.Sample(type), MariaDbTests.Sample(type, 1));
    }

    private async Task<(DatabaseConfig Config, string Connection)> Config(string name)
    {
        var connection = await MariaDb.ConnectionString($"rnh_{name}_{Guid.NewGuid():N}"[..30]);
        return (DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = connection }).Build(), _dir), connection);
    }

    private static MariaDbHuntarrDb Maria(string connection) =>
        new(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(connection).Options);

    /// <summary>What Program.cs does at startup.</summary>
    private void Start(DatabaseConfig config, string connection)
    {
        using var db = Maria(connection);
        config.Migrate(db, _log);
        db.Seed();
    }

    private static string Key(IEntityType type, object row) =>
        string.Join("|", type.FindPrimaryKey()!.Properties.Select(p => p.PropertyInfo!.GetValue(row)));

    [MariaDbFact]
    public async Task Copies_every_row_of_every_table_exactly_once_and_leaves_the_file_alone()
    {
        SqliteWith(EveryTable);
        SqliteWith(db => db.History.AddRange(Enumerable.Range(2001, 2500) // more than a page (1000)
            .Select(i => new HistoryEntry { Id = i, Timestamp = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), DisplayName = $"Item {i}" })));
        var hash = SHA256.HashData(await File.ReadAllBytesAsync(Sqlite));
        var (config, connection) = await Config("copy");

        Start(config, connection);

        Assert.Equal(hash, SHA256.HashData(await File.ReadAllBytesAsync(Sqlite))); // D4: only read
        await using (var source = SqliteDb())
        await using (var maria = Maria(connection))
        {
            foreach (var type in maria.Model.GetEntityTypes())
            {
                var from = (await MariaDbTests.Query(source, type.ClrType)).OrderBy(r => Key(type, r), StringComparer.Ordinal).ToList();
                var to = (await MariaDbTests.Query(maria, type.ClrType)).OrderBy(r => Key(type, r), StringComparer.Ordinal).ToList();
                Assert.True(from.Count == to.Count, $"{type.GetTableName()}: {from.Count} rows in SQLite, {to.Count} in MariaDB");
                Assert.NotEmpty(to);
                for (var i = 0; i < from.Count; i++) MariaDbTests.AssertSame(type, from[i], to[i]);
            }
            Assert.Equal(42, maria.GeneralSettings.Single().HistoryRetentionDays);

            var next = new HistoryEntry { Timestamp = DateTime.UtcNow }; // §5.6 step 4: after the copied 7, 1000, 2001..4500
            maria.History.Add(next);
            await maria.SaveChangesAsync();
            Assert.Equal(4501, next.Id);
        }
        Assert.Contains(_log.All, l => l.StartsWith("Copied ") && l.EndsWith("rn-huntarr.db was left as it was."));

        Start(config, connection); // DB-10: once only
        Assert.Contains(_log.All, l => l.StartsWith("MariaDB already holds RnHuntarr's data"));
        await using (var maria = Maria(connection))
            Assert.Equal(2503, await maria.History.CountAsync());
    }

    [MariaDbFact] // OPS-13
    public async Task A_backup_holds_every_row_and_fills_an_empty_database_again()
    {
        SqliteWith(EveryTable);
        SqliteWith(db => db.History.AddRange(Enumerable.Range(2001, 1500) // more than a page
            .Select(i => new HistoryEntry { Id = i, Timestamp = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), DisplayName = $"Item {i}" })));
        var (config, connection) = await Config("backup");
        Start(config, connection);
        File.Delete(Sqlite); // so that nothing can come from there
        Directory.CreateDirectory(Path.Combine(_dir, "data-protection"));

        var (status, message) = Backup.Save(config, new AppPaths(_dir), TimeProvider.System);

        Assert.True(status == "success", message);
        System.IO.Compression.ZipFile.ExtractToDirectory(Assert.Single(Directory.GetFiles(Path.Combine(_dir, "backups"))), _dir);
        var (again, second) = await Config("restored");
        Start(again, second);
        await using var before = Maria(connection);
        await using var copy = SqliteDb();
        await using var after = Maria(second);
        foreach (var type in before.Model.GetEntityTypes())
        {
            async Task<List<object>> Rows(HuntarrDb db) => [.. (await MariaDbTests.Query(db, type.ClrType)).Cast<object>().OrderBy(r => Key(type, r), StringComparer.Ordinal)];
            var (from, saved, to) = (await Rows(before), await Rows(copy), await Rows(after));
            Assert.NotEmpty(from);
            Assert.Equal((from.Count, from.Count), (saved.Count, to.Count));
            for (var i = 0; i < from.Count; i++)
            {
                MariaDbTests.AssertSame(type, from[i], saved[i]);
                MariaDbTests.AssertSame(type, from[i], to[i]);
            }
        }
    }

    [MariaDbFact] // OPS-14
    public async Task A_backup_is_restored_from_the_page_or_changes_nothing()
    {
        var (_, connection) = await Config("restore");
        Dictionary<string, string> settings = new() { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = connection };
        var jar = new CookieContainer();
        async Task<string> Instances(HttpClient http) => await http.GetStringAsync("/api/status");
        static async Task Add(HttpClient http, string name) => (await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name, enabled = false })).EnsureSuccessStatusCode();
        static async Task<byte[]> Restore(TestApp app, HttpClient http, byte[] zip)
        {
            using var response = await http.PostAsync("/api/system/restore", new ByteArrayContent(zip));
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var stopping = app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping;
            Assert.True(SpinWait.SpinUntil(() => stopping.IsCancellationRequested, TimeSpan.FromSeconds(10)));
            return zip;
        }
        byte[] zip;
        string dir;
        await using (var app = new TestApp(settings: settings) { MakesOwnKey = true, KeepConfigDir = true })
        {
            dir = app.ConfigDir;
            var http = app.Api(jar: jar);
            await Add(http, "Backed up");
            zip = await http.GetByteArrayAsync("/api/system/backup");
            await Add(http, "Added later");
            await File.WriteAllTextAsync(Path.Combine(dir, "data-protection", "key-of-now.xml"), "<key/>");
            await Restore(app, http, zip);
        }

        await using (var app = new TestApp(settings: settings, configDir: dir) { MakesOwnKey = true, KeepConfigDir = true })
        {
            var http = app.Api(signIn: false, jar); // the keys came along
            Assert.Contains("Backed up", await Instances(http));
            Assert.DoesNotContain("Added later", await Instances(http));
            Assert.Null(JsonNode.Parse(await http.GetStringAsync("/api/system/info"))!["restore_problem"]);
            Assert.False(File.Exists(Path.Combine(dir, "data-protection", "key-of-now.xml")));
            Assert.Empty(Directory.GetDirectories(dir, "restore-*"));
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "backups"), "before-restore-*.zip"));
            await Add(http, "After the restore"); // ids go on after the restored ones
            await Restore(app, http, zip);
        }

        // it can't be read any more by the time it starts, in the last table
        using (var pending = new SqliteConnection($"Data Source={Path.Combine(dir, "restore-pending", "rn-huntarr.db")};Pooling=False"))
        {
            pending.Open();
            using var spoil = pending.CreateCommand();
            spoil.CommandText = "UPDATE \"user\" SET created_at = 'not a date'";
            Assert.Equal(1, spoil.ExecuteNonQuery());
        }
        await using (var app = new TestApp(settings: settings, configDir: dir) { MakesOwnKey = true })
        {
            var http = app.Api(signIn: false, jar);
            Assert.Contains("After the restore", await Instances(http));
            Assert.Contains("Nothing in MariaDB was changed.", JsonNode.Parse(await http.GetStringAsync("/api/system/info"))!["restore_problem"]!.GetValue<string>());
            Assert.Empty(Directory.GetDirectories(dir, "restore-*"));
        }
    }

    [MariaDbFact]
    public async Task An_existing_install_moves_over_with_its_account_and_settings()
    {
        string dir;
        await using (var first = new TestApp(settings: new() { ["DB_ENGINE"] = "sqlite" }) { KeepConfigDir = true })
        {
            dir = first.ConfigDir;
            using var put = await first.Api().PutAsync("/api/settings/general", JsonContent.Create(new { history_retention_days = 42 }));
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }
        var (_, connection) = await Config("move");

        await using var second = new TestApp(settings: new() { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = connection }, configDir: dir);
        var api = second.Api(); // signs in with the copied account
        Assert.Equal(42, JsonNode.Parse(await api.GetStringAsync("/api/settings/general"))!["history_retention_days"]!.GetValue<int>());
        Assert.Equal("mariadb", JsonNode.Parse(await api.GetStringAsync("/api/system/info"))!["database"]!.GetValue<string>());
    }

    [MariaDbFact]
    public async Task A_database_already_in_use_is_left_alone()
    {
        var (config, connection) = await Config("inuse");
        Start(config, connection); // a fresh install on MariaDB: no file yet
        SqliteWith(db => db.GeneralSettings.Single().HistoryRetentionDays = 42);

        Start(config, connection);

        Assert.Contains(_log.All, l => l.StartsWith("MariaDB already holds RnHuntarr's data") && l.EndsWith("rn-huntarr.db is not used."));
        await using var maria = Maria(connection);
        Assert.NotEqual(42, maria.GeneralSettings.Single().HistoryRetentionDays);
    }

    [MariaDbFact]
    public async Task A_value_too_long_for_MariaDB_stops_the_copy_before_it_starts()
    {
        SqliteWith(db => db.ArrCache.Add(new ArrCacheEntry { InstanceId = Guid.NewGuid(), Key = new string('k', 300) }));
        var (config, connection) = await Config("long");

        var e = Assert.Throws<DatabaseConfigException>(() => Start(config, connection));

        Assert.Contains("arr_cache.key has a value of 300 characters (MariaDB holds 255)", e.Message); // DB-09
        await using var maria = Maria(connection);
        Assert.True(SqliteImport.IsEmpty(maria));
    }

    [MariaDbFact]
    public async Task A_failure_mid_copy_keeps_nothing_and_the_next_start_copies_everything()
    {
        SqliteWith(EveryTable);
        SqliteWith(db => db.Database.ExecuteSqlRaw("""UPDATE "user" SET created_at = 'not a date'""")); // the last table
        var (config, connection) = await Config("fail");

        var e = Assert.Throws<DatabaseConfigException>(() => Start(config, connection));

        Assert.Contains("failed at table user", e.Message); // DB-08
        await using (var maria = Maria(connection))
            Assert.True(SqliteImport.IsEmpty(maria)); // the tables before it were rolled back too

        SqliteWith(db => db.Database.ExecuteSqlRaw("""UPDATE "user" SET created_at = '2026-12-17 10:00:00'"""));
        Start(config, connection);
        await using (var maria = Maria(connection))
        {
            Assert.Equal(2, await maria.Users.CountAsync());
            Assert.Equal(2, await maria.History.CountAsync());
        }
    }

    /// <summary>Collects formatted log lines.</summary>
    private sealed class Lines : ILogger
    {
        public readonly List<string> All = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            All.Add(formatter(state, exception));
    }
}
