using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySql.Data.MySqlClient;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>DB-01/02/03/11/12: choosing the database, without a MariaDB server.</summary>
public sealed class DatabaseConfigTests
{
    private static DatabaseConfig From(string? engine, string? connection = null) =>
        DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_ENGINE"] = engine, ["DB_CONNECTION_STRING"] = connection }).Build(), "/config");

    private const string Good = "Server=mariadb;Database=rnhuntarr;User=rnh;Password=hunter2";

    [Theory]
    [InlineData(null, "sqlite")]
    [InlineData("", "sqlite")]
    [InlineData(" SQLite ", "sqlite")]
    [InlineData("mariadb", "mariadb")]
    [InlineData("MySQL", "mariadb")]
    public void Picks_the_engine(string? engine, string expected) => Assert.Equal(expected, From(engine, Good).Engine);

    [Theory]
    [InlineData("postgres", Good, "DB_ENGINE=postgres isn't supported")]
    [InlineData("mariadb", null, "needs DB_CONNECTION_STRING")]
    [InlineData("mariadb", "Server=mariadb;User=rnh;Password=hunter2", "has no Database=")]
    [InlineData("mariadb", "Database=x;User=rnh;Password=hunter2", "has no Server=")]
    [InlineData("mariadb", "Server=mariadb;Database=x;Password=hunter2;Bogus=1", "isn't a valid connection string")]
    public void Refuses_settings_that_cannot_work(string engine, string? connection, string message)
    {
        var e = Assert.Throws<DatabaseConfigException>(() => From(engine, connection));
        Assert.Contains(message, e.Message);
        Assert.DoesNotContain("hunter2", e.Message); // DB-11
    }

    [Fact]
    public void Describes_the_database_without_the_password()
    {
        Assert.Equal("MariaDB database rnhuntarr at mariadb:3306 as rnh", From("mariadb", Good).Describe());
        Assert.Equal($"SQLite at {Path.Combine("/config", "rn-huntarr.db")}", From(null).Describe());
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
        await using var app = new TestApp(settings: new() { ["DB_ENGINE"] = "mariadb" });
        Assert.Contains("needs DB_CONNECTION_STRING", Assert.Throws<DatabaseConfigException>(() => app.Server).Message);
    }

    [Fact]
    public async Task System_info_names_the_database()
    {
        await using var app = new TestApp(settings: new() { ["DB_ENGINE"] = "" }); // the default, also in RNH_TEST_DB=mariadb runs
        Assert.Equal("sqlite", JsonNode.Parse(await app.Api().GetStringAsync("/api/system/info"))!["database"]!.GetValue<string>()); // DB-12
    }
}

/// <summary>DB-02/04: a fresh install on MariaDB, no SQLite file involved.</summary>
public sealed class MariaDbStartupTests
{
    [MariaDbFact]
    public async Task Starts_on_an_empty_MariaDB_sets_up_and_keeps_its_data_across_a_restart()
    {
        var settings = new Dictionary<string, string> { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = await MariaDb.ConnectionString($"rnh_start_{Guid.NewGuid():N}"[..30]) };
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
        Assert.Equal("mariadb", JsonNode.Parse(await again.GetStringAsync("/api/system/info"))!["database"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(dir, "rn-huntarr.db"))); // nothing went to SQLite
    }

    [MariaDbFact]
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
        await using var app = new TestApp(settings: new() { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = limited.ConnectionString });

        var e = Assert.Throws<DatabaseConfigException>(() => app.Server);
        Assert.Contains("CREATE DATABASE `rnh_missing` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", e.Message);
        Assert.DoesNotContain("hunter2", e.Message);
    }
}
