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

/// <summary>OPS-13..15: backups of MariaDB as a SQLite file, until R4.</summary>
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

    private HuntarrDb SqliteDb() => new(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={Sqlite}").Options);

    private async Task<(DatabaseConfig Config, string Connection)> Config(string name)
    {
        var connection = await MariaDb.ConnectionString($"rnh_{name}_{Guid.NewGuid():N}"[..30]);
        return (DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_CONNECTION_STRING"] = connection }).Build(), _dir), connection);
    }

    private static MariaDbHuntarrDb Maria(string connection) =>
        new(new DbContextOptionsBuilder<MariaDbHuntarrDb>().UseMariaDb(connection).Options);

    [Fact] // OPS-15: a backup made before an update finds SQLite's migration by its place from the end
    public void Both_migration_sets_go_on_alike()
    {
        static List<string> Names(HuntarrDb db) => [.. db.Database.GetMigrations().Select(m => m[(m.IndexOf('_') + 1)..])];
        using var maria = new MariaDbDesignFactory().CreateDbContext([]);
        using var sqlite = SqliteDb();
        var theirs = Names(maria)[1..];
        Assert.Equal(theirs, Names(sqlite)[^theirs.Count..]);
    }

    [Theory] // OPS-15
    [InlineData(1)]
    [InlineData(int.MaxValue)] // from the first version with MariaDB
    public async Task An_update_backs_MariaDB_up_as_it_was(int behind)
    {
        var (config, connection) = await Config("update");
        config.Migrate(Maria(connection), _log, beforeUpdate: () => Assert.Fail("a new install has nothing to back up"));
        await MariaDb.Drop(new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(connection).Database);
        Directory.CreateDirectory(Path.Combine(_dir, "data-protection"));
        await using var db = Maria(connection);
        await using var sqlite = SqliteDb();
        var (theirs, mine) = (db.Database.GetMigrations().ToList(), sqlite.Database.GetMigrations().ToList());
        behind = Math.Min(behind, theirs.Count - 1);
        await db.Database.MigrateAsync(theirs[^(behind + 1)]);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO schedules (id, hour, minute, days, action, target, enabled, last_fired_on, created_at) VALUES ('5f0c1b8e-0000-4000-8000-000000000abc', 3, 0, '[]', 'backup', 'global', 1, '2026-12-17', '2026-12-17 13:45:12.123456')");

        var folder = Directory.CreateDirectory(Path.Combine(_dir, "backups")).FullName;
        for (var i = 1; i <= Backup.KeepUpdates; i++)
        {
            var old = Path.Combine(folder, $"before-update-to-0.1.{i}-2026-01-0{i}-000000.zip");
            await File.WriteAllTextAsync(old, "");
            File.SetLastWriteTimeUtc(old, new DateTime(2026, 1, i, 0, 0, 0, DateTimeKind.Utc));
        }

        void Update() => config.Migrate(db, _log, beforeUpdate: () => Assert.Null(Backup.BeforeUpdate(config, new AppPaths(_dir), TimeProvider.System, _log)));
        Update();
        Update();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        System.IO.Compression.ZipFile.ExtractToDirectory(Assert.Single(Directory.GetFiles(folder), f => !f.Contains("to-0.1.")), _dir);
        Assert.Equal(Backup.KeepUpdates, Directory.GetFiles(folder).Length);
        Assert.DoesNotContain(Directory.GetFiles(folder), f => f.Contains("to-0.1.1-")); // the oldest went
        Assert.Equal(mine[^(behind + 1)], (await sqlite.Database.GetAppliedMigrationsAsync()).Last());
        await sqlite.Database.MigrateAsync(); // as restoring it does
        var s = await sqlite.Schedules.SingleAsync();
        Assert.Equal((Guid.Parse("5f0c1b8e-0000-4000-8000-000000000abc"), true, new DateOnly(2026, 12, 17), new DateTime(2026, 12, 17, 13, 45, 12, DateTimeKind.Utc).AddTicks(1234560)),
            (s.Id, s.Enabled, s.LastFiredOn!.Value, s.CreatedAt));
    }

    [Fact] // OPS-14
    public async Task A_backup_is_restored_from_the_page_or_changes_nothing()
    {
        var (_, connection) = await Config("restore");
        Dictionary<string, string> settings = new() { ["DB_CONNECTION_STRING"] = connection };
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
