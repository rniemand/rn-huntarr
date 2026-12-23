using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Engine;

namespace RnHuntarr.Tests;

/// <summary>OPS-08: GET /api/system/backup. OPS-09: the backup schedule.</summary>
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

    [Fact] // OPS-09
    public async Task A_schedule_saves_backups_and_keeps_the_newest_seven()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock, settings: Sqlite);
        var http = app.Api();
        using (var wrong = await http.PostAsJsonAsync("/api/schedules", new { hour = 3, minute = 0, action = "backup", target = "app:sonarr" }))
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        (await http.PostAsJsonAsync("/api/schedules", new { hour = 3, minute = 0, action = "backup", target = "global" })).EnsureSuccessStatusCode();
        var folder = Directory.CreateDirectory(Path.Combine(app.ConfigDir, "backups")).FullName;
        string[] mine = ["notes.txt", "rn-huntarr-0.2.1-2020-01-01.zip"];
        foreach (var name in mine) File.WriteAllText(Path.Combine(folder, name), "");
        // An older version whose name sorts last; six of these eight stay beside the new one.
        for (var day = 1; day <= 8; day++) File.WriteAllText(Path.Combine(folder, $"rn-huntarr-0.2.99-2026-12-0{day}-0300.zip"), "");

        using var scheduler = new Scheduler(app.Services.GetRequiredService<IServiceScopeFactory>(), new SettingsChanged(), clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler>.Instance);
        await scheduler.Tick();

        var files = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Except(mine).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(mine.Length + 7, Directory.GetFiles(folder).Length);
        Assert.Equal(["03", "04", "05", "06", "07", "08", "09"], files.Select(f => f[^11..^9]).Order());
        var saved = Assert.Single(files, f => f.EndsWith("-2026-12-09-0300.zip"));
        using (var zip = ZipFile.OpenRead(Path.Combine(folder, saved))) Assert.Contains(zip.Entries, e => e.FullName == "rn-huntarr.db" && e.Length > 0);
        Assert.Contains($"Saved {saved}", await http.GetStringAsync("/api/schedules/history"));
    }

    [Fact] // OPS-09
    public void A_failed_backup_says_so_and_leaves_the_earlier_ones()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-backup-");
        try
        {
            var folder = dir.CreateSubdirectory("backups").FullName;
            for (var day = 1; day <= 9; day++) File.WriteAllText(Path.Combine(folder, $"rn-huntarr-0.2.1-2026-12-0{day}-0300.zip"), "");
            Directory.CreateDirectory(Path.Combine(dir.FullName, "rn-huntarr.db")); // can't be opened as a database

            var (status, message) = Backup.Save(DatabaseConfig.From(new ConfigurationBuilder().Build(), dir.FullName), new AppPaths(dir.FullName), TimeProvider.System);

            Assert.Equal("error", status);
            Assert.StartsWith("The backup failed: ", message);
            Assert.Equal(9, Directory.GetFiles(folder).Length);
        }
        finally { dir.Delete(recursive: true); }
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
        Assert.Equal("error", Backup.Save(maria, new AppPaths("."), TimeProvider.System).Status);
    }
}
