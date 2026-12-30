using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySql.Data.MySqlClient;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>DB-02/03/11/16: the settings that name the database, without a server.</summary>
public sealed class DatabaseConfigTests
{
    private static DatabaseConfig From(string? connection, string? engine = null, string configDir = "/config") =>
        DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_ENGINE"] = engine, ["DB_CONNECTION_STRING"] = connection }).Build(), configDir);

    private const string Good = "Server=mariadb;Database=rnhuntarr;User=rnh;Password=hunter2";

    [Theory] // DB-16: left over from when there was a choice
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mariadb")]
    [InlineData("MySQL")]
    public void Another_engine_is_ignored(string? engine) => Assert.StartsWith("MariaDB database rnhuntarr", From(Good, engine).Describe());

    [Theory]
    [InlineData(null, "set DB_CONNECTION_STRING")]
    [InlineData(" ", "set DB_CONNECTION_STRING")]
    [InlineData("Server=mariadb;User=rnh;Password=hunter2", "has no Database=")]
    [InlineData("Database=x;User=rnh;Password=hunter2", "has no Server=")]
    [InlineData("Server=mariadb;Database=x;Password=hunter2;Bogus=1", "isn't a valid connection string")]
    public void Refuses_settings_that_cannot_work(string? connection, string message)
    {
        var e = Assert.Throws<DatabaseConfigException>(() => From(connection));
        Assert.Contains(message, e.Message);
        Assert.DoesNotContain("hunter2", e.Message); // DB-11
        Assert.DoesNotContain("rn-huntarr.db", e.Message); // there is none
    }

    [Fact] // DB-16, DB-17
    public void An_install_on_SQLite_is_told_how_to_move_over()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-old-");
        try
        {
            var none = Assert.Throws<DatabaseConfigException>(() => From(Good, " SQLite ", dir.FullName)).Message;
            Assert.StartsWith("SQLite is no longer supported", none);
            Assert.DoesNotContain("rn-huntarr.db", none);

            File.WriteAllText(Path.Combine(dir.FullName, "rn-huntarr.db"), "old");
            foreach (var (message, start) in new[] { (Assert.Throws<DatabaseConfigException>(() => From(Good, "sqlite", dir.FullName)).Message, "SQLite is no longer supported"),
                (Assert.Throws<DatabaseConfigException>(() => From(null, null, dir.FullName)).Message, "RnHuntarr needs a MariaDB database: set DB_CONNECTION_STRING") })
            {
                Assert.StartsWith(start, message);
                Assert.Contains($"rn-huntarr.db in {dir.FullName} holds data", message);
                Assert.Contains($"start version {DatabaseConfig.LastSqliteVersion} once with DB_ENGINE=mariadb", message);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Describes_the_database_without_the_password()
    {
        Assert.Equal("MariaDB database rnhuntarr at mariadb:3306 as rnh", From(Good).Describe());
    }

    [Theory]
    [InlineData("Server=x;User=u;Password=hunter2;Database=d", "Server=x;User=u;Password=[REDACTED];Database=d")]
    [InlineData("server=x; pwd = s3cr3t", "server=x; pwd = [REDACTED]")]
    public void Redacts_connection_string_passwords(string input, string expected) => Assert.Equal(expected, Logging.Redact(input));

    [Fact]
    public void Gives_up_on_an_unreachable_server_naming_it_without_the_password()
    {
        var m = new MySqlConnectionStringBuilder("Server=127.0.0.1;Port=1;Database=x;User=rnh;Password=hunter2");
        var e = Assert.Throws<DatabaseConfigException>(() => DatabaseConfig.WaitForServer(m, TimeSpan.FromSeconds(1), NullLogger.Instance));
        Assert.StartsWith("Can't reach MariaDB at 127.0.0.1:1 after 1 s", e.Message); // DB-03
        Assert.DoesNotContain("hunter2", e.Message);
    }

    [Fact]
    public async Task Startup_stops_on_a_bad_setting()
    {
        await using var app = new TestApp(settings: new() { ["DB_CONNECTION_STRING"] = "" });
        Assert.Contains("set DB_CONNECTION_STRING", Assert.Throws<DatabaseConfigException>(() => app.Server).Message);
    }
}

/// <summary>DB-04, DB-17: starting on a new, an empty and a used database.</summary>
public sealed class MariaDbStartupTests
{
    [Fact]
    public async Task Starts_on_an_empty_MariaDB_sets_up_and_keeps_its_data_across_a_restart()
    {
        var settings = new Dictionary<string, string> { ["DB_CONNECTION_STRING"] = await MariaDb.ConnectionString($"rnh_start_{Guid.NewGuid():N}"[..30]) };
        string dir;
        await using (var first = new TestApp(settings: settings) { KeepConfigDir = true })
        {
            dir = first.ConfigDir;
            var api = first.Api(); // setup: creates the account
            using var put = await api.PutAsync("/api/settings/general", JsonContent.Create(new { history_retention_days = 42 }));
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }
        await using var second = new TestApp(settings: settings, configDir: dir);
        var again = second.Api(); // the account exists now: this signs in
        Assert.Equal(42, JsonNode.Parse(await again.GetStringAsync("/api/settings/general"))!["history_retention_days"]!.GetValue<int>());
    }

    [Fact] // DB-17
    public async Task Data_of_an_older_version_is_never_left_behind_without_a_word_and_never_touched()
    {
        var name = $"rnh_start_{Guid.NewGuid():N}"[..30];
        var settings = new Dictionary<string, string> { ["DB_CONNECTION_STRING"] = await MariaDb.ConnectionString(name) };
        var dir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
        var file = Path.Combine(Directory.CreateDirectory(dir).FullName, "rn-huntarr.db");
        var (bytes, at) = ("SQLite format 3\0 and the rest"u8.ToArray(), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        async Task Refused()
        {
            await using var app = new TestApp(settings: settings, configDir: dir) { KeepConfigDir = true };
            var message = Assert.Throws<DatabaseConfigException>(() => app.Server).Message;
            Assert.Contains($"the database {name} is empty", message);
            Assert.Contains($"start version {DatabaseConfig.LastSqliteVersion} once", message);
        }
        await using var db = new HuntarrDb(new DbContextOptionsBuilder<HuntarrDb>().UseMariaDb(settings["DB_CONNECTION_STRING"]).Options);
        try
        {
            await File.WriteAllBytesAsync(file, bytes);
            File.SetLastWriteTimeUtc(file, at);

            await Refused(); // a new database
            Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM information_schema.TABLES WHERE TABLE_SCHEMA = {name}").SingleAsync());
            await db.Database.MigrateAsync();
            await Refused(); // one where the old version's copy failed

            db.Seed();
            var log = new ListLogger();
            DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(settings!).Build(), dir).Migrate(db, log);
            Assert.Contains(log.Lines, l => l.Contains("rn-huntarr.db") && l.Contains("is not used")); // it may be the newer
            await using (var used = new TestApp(settings: settings, configDir: dir) { KeepConfigDir = true }) await used.Api().GetStringAsync("/api/status");

            Assert.Equal((at, ["rn-huntarr.db"]), (File.GetLastWriteTimeUtc(file), Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).ToArray()), (a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            await MariaDb.Drop(name);
        }
    }

    [Fact]
    public async Task Says_how_to_create_the_database_when_the_user_may_not()
    {
        var root = new MySqlConnectionStringBuilder(await MariaDb.ConnectionString(""));
        var user = $"rnh{Guid.NewGuid():N}"[..16];
        await using (var c = new MySqlConnection(root.ConnectionString))
        {
            await c.OpenAsync();
            await new MySqlCommand($"CREATE USER '{user}'@'%' IDENTIFIED BY 'hunter2'", c).ExecuteNonQueryAsync();
        }
        var limited = new MySqlConnectionStringBuilder(root.ConnectionString) { UserID = user, Password = "hunter2", Database = "rnh_missing" };
        await using var app = new TestApp(settings: new() { ["DB_CONNECTION_STRING"] = limited.ConnectionString });

        var e = Assert.Throws<DatabaseConfigException>(() => app.Server);
        Assert.Contains("CREATE DATABASE `rnh_missing` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", e.Message);
        Assert.DoesNotContain("hunter2", e.Message);
    }
}
