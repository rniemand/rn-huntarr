using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>OPS-08: GET /api/system/backup.</summary>
public sealed class BackupTests
{
    private static readonly Dictionary<string, string> Sqlite = new() { ["DB_ENGINE"] = "sqlite" };

    [Fact]
    public async Task A_backup_unzipped_into_an_empty_config_dir_is_the_same_install()
    {
        var restored = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
        var jar = new CookieContainer();
        await using (var app = new TestApp(settings: Sqlite) { MakesOwnKey = true })
        {
            var http = app.Api(jar: jar);
            (await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "Kept", enabled = false })).EnsureSuccessStatusCode(); // still in the WAL file

            using var response = await http.GetAsync("/api/system/backup");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Matches(@"^""?rn-huntarr-\d+\.\d+\.\d+-\d{4}-\d\d-\d\d\.zip""?$", response.Content.Headers.ContentDisposition!.FileName);
            using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
            Assert.All(zip.Entries, e => Assert.Matches(@"^(rn-huntarr\.db|data-protection/key-[^/]+\.xml)$", e.FullName));
            zip.ExtractToDirectory(restored);
        }

        using (var db = new SqliteConnection($"Data Source={Path.Combine(restored, "rn-huntarr.db")};Pooling=False"))
        {
            db.Open();
            using var mode = db.CreateCommand();
            mode.CommandText = "PRAGMA journal_mode";
            Assert.Equal("wal", mode.ExecuteScalar());
        }
        await using var second = new TestApp(settings: Sqlite, configDir: restored) { MakesOwnKey = true };
        // The old session cookie, so the keys came along too; the client doesn't sign in.
        Assert.Contains("Kept", await second.Api(signIn: false, jar).GetStringAsync("/api/status"));
    }

    [Fact]
    public async Task On_MariaDB_it_says_to_back_that_up_instead()
    {
        var maria = DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = "Server=db;Database=x;User=x;Password=x" }).Build(), ".");
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton(maria)), settings: Sqlite);

        using var response = await app.Api().GetAsync("/api/system/backup");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("mariadb-dump", await response.Content.ReadAsStringAsync());
    }
}
