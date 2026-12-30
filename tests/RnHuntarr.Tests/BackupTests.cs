using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Engine;

namespace RnHuntarr.Tests;

/// <summary>OPS-08: GET /api/system/backup. OPS-09: the backup schedule. OPS-10: POST /api/system/restore. OPS-11/12: the saved backups.</summary>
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

        using var scheduler = new Scheduler(app.Services.GetRequiredService<IServiceScopeFactory>(), new SettingsChanged(), clock, app.Services.GetRequiredService<BackgroundJobs>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler>.Instance);
        await scheduler.Tick();

        var files = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Except(mine).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(mine.Length + 7, Directory.GetFiles(folder).Length);
        Assert.Equal(["03", "04", "05", "06", "07", "08", "09"], files.Select(f => f[^11..^9]).Order());
        var saved = Assert.Single(files, f => f.EndsWith("-2026-12-09-0300.zip"));
        using (var zip = ZipFile.OpenRead(Path.Combine(folder, saved))) Assert.Contains(zip.Entries, e => e.FullName == "rn-huntarr.db" && e.Length > 0);
        Assert.Contains($"Saved {saved}", await http.GetStringAsync("/api/schedules/history"));
    }

    [Fact] // OPS-15
    public async Task An_update_that_changes_the_database_backs_it_up_first()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string before;
        using (var db = Open(Path.Combine(dir, "rn-huntarr.db")))
        {
            before = db.Database.GetMigrations().ToList()[^2];
            db.Database.Migrate(before);
            db.Database.ExecuteSqlRaw("CREATE TABLE mark (text TEXT); INSERT INTO mark VALUES ('Kept')"); // no entities: they are of the version after
        }
        for (var i = 1; i <= 3; i++)
        {
            var old = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "backups")).FullName, $"before-update-to-0.1.{i}-2026-01-0{i}-000000.zip");
            File.WriteAllText(old, "");
            File.SetLastWriteTimeUtc(old, new DateTime(2026, 1, i, 0, 0, 0, DateTimeKind.Utc));
        }

        await using var app = new TestApp(settings: Sqlite, configDir: dir);
        await app.Api().GetStringAsync("/api/status");

        var made = Directory.GetFiles(Path.Combine(dir, "backups")).Order().ToList();
        Assert.Equal(3, made.Count); // the oldest went
        Assert.DoesNotContain(made, f => f.Contains("to-0.1.1-"));
        var zip = Assert.Single(made, f => !f.Contains("to-0.1."));
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, Path.Combine(dir, "out"));
        using var saved = Open(Path.Combine(dir, "out", "rn-huntarr.db"));
        Assert.Equal(before, saved.Database.GetAppliedMigrations().Last());
        Assert.Equal("Kept", saved.Database.SqlQueryRaw<string>("SELECT text AS Value FROM mark").AsEnumerable().Single());

        static HuntarrDb Open(string path) => new(new DbContextOptionsBuilder<HuntarrDb>().UseSqlite($"Data Source={path};Pooling=False").Options);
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

            var (status, message) = Backup.Save(DatabaseConfig.From(new ConfigurationBuilder().Build(), dir.FullName), new AppPaths(dir.FullName), TimeProvider.System, 7, "");

            Assert.Equal("error", status);
            Assert.StartsWith("The backup failed: ", message);
            Assert.Equal(9, Directory.GetFiles(folder).Length);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact] // NOTIFY-16
    public async Task A_failed_scheduled_backup_is_sent_to_notification_targets()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock, settings: Sqlite);
        var http = app.Api();
        (await http.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = "https://hooks.example/in" })).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("/api/schedules", new { hour = 3, minute = 0, action = "backup", target = "global" })).EnsureSuccessStatusCode();
        File.WriteAllText(Path.Combine(app.ConfigDir, "backups"), ""); // a file where the folder goes

        using var scheduler = new Scheduler(app.Services.GetRequiredService<IServiceScopeFactory>(), new SettingsChanged(), clock, app.Services.GetRequiredService<BackgroundJobs>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler>.Instance);
        await scheduler.Tick();

        List<string> Sent() => [.. app.Arr.Requests.Where(r => r.Url == "https://hooks.example/in").Select(r => r.Body!)];
        for (var until = DateTime.UtcNow.AddSeconds(10); Sent().Count == 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        var m = System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(Sent()))!;
        Assert.Equal(("backup_failed", "warning"), (m["event"]!.GetValue<string>(), m["level"]!.GetValue<string>()));
        Assert.StartsWith("The backup failed: ", m["body"]!.GetValue<string>());
    }

    [Fact] // OPS-16
    public async Task Scheduled_backups_are_copied_to_a_second_folder_that_is_there()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock, settings: Sqlite);
        var http = app.Api();
        var second = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", Guid.NewGuid().ToString("N"));
        async Task<HttpStatusCode> Set(object body) => (await http.PutAsJsonAsync("/api/settings/general", body)).StatusCode;
        foreach (var bad in new[] { "backups", second, Path.Combine(app.ConfigDir, "backups") }) Assert.Equal(HttpStatusCode.BadRequest, await Set(new { backup_folder = bad }));
        Directory.CreateDirectory(second);
        Assert.Equal(HttpStatusCode.OK, await Set(new { backup_folder = second, backup_keep = 2 }));
        Assert.Empty(Directory.GetFiles(second)); // what it tried with is gone
        File.WriteAllText(Path.Combine(second, "notes.txt"), "");
        (string, string) Save() => Backup.Save(app.Services.GetRequiredService<DatabaseConfig>(), new AppPaths(app.ConfigDir), clock, 2, second);
        for (var n = 0; n < 3; n++) { Assert.Equal("success", Save().Item1); clock.Advance(TimeSpan.FromDays(1)); }

        static List<string> Zips(string folder) => [.. Directory.GetFiles(folder, "*.zip").Select(f => Path.GetFileName(f)!).Order()];
        Assert.Equal((2, 3), (Zips(second).Count, Directory.GetFiles(second).Length));
        Assert.Equal(Zips(Path.Combine(app.ConfigDir, "backups")), Zips(second));

        Directory.Delete(second, recursive: true); // the NAS is away
        var (status, message) = Save();
        Assert.Equal("error", status);
        Assert.Contains("but not in", message);
        Assert.False(Directory.Exists(second));
    }

    [Fact] // NOTIFY-28
    public async Task Another_schedule_that_fails_is_told_too()
    {
        await using var app = new TestApp(settings: Sqlite);
        var http = app.Api();
        (await http.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = "https://hooks.example/in" })).EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Schedules.Add(new() { Id = id, Hour = 3, Action = "pause", Target = $"instance:{Guid.NewGuid()}" });
            await db.SaveChangesAsync();
        }
        await app.Services.GetRequiredService<Scheduler>().RunNow(id, default);
        List<string> Sent() => [.. app.Arr.Requests.Where(r => r.Url == "https://hooks.example/in").Select(r => r.Body!)];
        for (var until = DateTime.UtcNow.AddSeconds(10); Sent().Count == 0 && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Contains("schedule_failed", Assert.Single(Sent()));
    }

    [Fact] // SCHED-12
    public async Task A_backup_missed_while_RnHuntarr_was_off_is_made_once_when_it_is_back()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)); // a Wednesday
        await using var app = new TestApp(clock: clock, settings: Sqlite);
        var http = app.Api();
        async Task Add(int hour, string action, params string[] days) =>
            (await http.PostAsJsonAsync("/api/schedules", new { hour, minute = 0, action, target = "global", days })).EnsureSuccessStatusCode();
        Scheduler Started() => new(app.Services.GetRequiredService<IServiceScopeFactory>(), new SettingsChanged(), clock, app.Services.GetRequiredService<BackgroundJobs>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler>.Instance);
        async Task<List<string>> Runs() => [.. System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync("/api/schedules/history"))!.AsArray()
            .Select(r => r!["action"]!.GetValue<string>() + ": " + r["message"]!.GetValue<string>())];
        void At(int day, int hour, int minute = 0) => clock.AdjustTime(new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.Zero)); // moves no timers

        await Add(3, "backup");
        await Add(3, "pause");
        using (var first = Started()) await first.Tick();
        Assert.Empty(await Runs()); // 03:00 was before the entry was made

        At(12, 9);
        using (var second = Started())
        {
            await second.Tick();
            Assert.EndsWith("It was due at 2026-12-12 03:00, when RnHuntarr wasn't running.", Assert.Single(await Runs())); // one for three days, and no pause
            At(12, 9, 1);
            await second.Tick();
        }
        using (var third = Started())
        {
            await third.Tick();
            Assert.Single(await Runs());

            await Add(9, "backup", "monday"); // made on Saturday
            At(13, 3);
            await third.Tick();
            Assert.Equal(3, (await Runs()).Count); // both 03:00 entries, on time
            Assert.DoesNotContain("due at", (await Runs())[0] + (await Runs())[1]);

            At(15, 2); // asleep since Sunday 03:00: Monday's 03:00 and 09:00 were missed, Tuesday's isn't due yet
            await third.Tick();
        }
        Assert.Equal(["2026-12-14 03:00", "2026-12-14 09:00"], (await Runs()).Take(2).Select(m => m.Split("due at ")[1][..16]).Order());
        Assert.Equal(5, (await Runs()).Count);
    }

    [Fact] // OPS-11
    public async Task Saved_backups_are_listed_downloaded_and_restored_by_name_and_nothing_else_is()
    {
        await using var app = new TestApp(settings: Sqlite);
        var http = app.Api();
        Assert.Equal("[]", await http.GetStringAsync("/api/system/backups")); // no folder yet
        var zip = await http.GetByteArrayAsync("/api/system/backup");
        var folder = Directory.CreateDirectory(Path.Combine(app.ConfigDir, "backups")).FullName;
        foreach (var (name, day) in new[] { ("old #1.zip", 1), ("new.zip", 2) })
        {
            File.WriteAllBytes(Path.Combine(folder, name), zip);
            File.SetLastWriteTimeUtc(Path.Combine(folder, name), new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));
        }
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "");
        File.WriteAllBytes(Path.Combine(app.ConfigDir, "outside.zip"), zip);

        var list = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync("/api/system/backups"))!.AsArray();
        Assert.Equal(["new.zip", "old #1.zip"], list.Select(b => b!["name"]!.GetValue<string>()));
        Assert.Equal(zip.Length, list[0]!["size"]!.GetValue<long>());
        Assert.Equal("2026-12-02T00:00:00Z", list[0]!["saved_at"]!.GetValue<string>());
        using (var file = await http.GetAsync("/api/system/backups/old%20%231.zip"))
        {
            Assert.Equal(zip, await file.Content.ReadAsByteArrayAsync());
            Assert.True(file.Headers.CacheControl!.NoStore);
        }

        foreach (var name in new[] { "notes.txt", "gone.zip", "..%2Foutside.zip", "..%5Coutside.zip" })
        {
            using var get = await http.GetAsync($"/api/system/backups/{name}");
            using var post = await http.PostAsync($"/api/system/backups/{name}/restore", null);
            using var delete = await http.DeleteAsync($"/api/system/backups/{name}"); // OPS-12
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (get.StatusCode, post.StatusCode, delete.StatusCode));
        }
        Assert.True(File.Exists(Path.Combine(folder, "notes.txt")) && File.Exists(Path.Combine(app.ConfigDir, "outside.zip")));
        using (var deleted = await http.DeleteAsync("/api/system/backups/old%20%231.zip")) Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode); // OPS-12
        Assert.Equal(["new.zip"], Directory.GetFiles(folder, "*.zip").Select(Path.GetFileName));
        using (var anyone = await app.Api(signIn: false).GetAsync("/api/system/backups")) Assert.Equal(HttpStatusCode.Unauthorized, anyone.StatusCode);

        var stopping = app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping;
        using var restore = await http.PostAsync("/api/system/backups/new.zip/restore", null);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        Assert.True(SpinWait.SpinUntil(() => stopping.IsCancellationRequested, TimeSpan.FromSeconds(10)));
        Assert.True(File.Exists(Path.Combine(app.ConfigDir, "restore-pending", "rn-huntarr.db")));
        Assert.True(File.Exists(Path.Combine(folder, "new.zip"))); // still there to restore again
        Assert.Single(Directory.GetFiles(folder, "before-restore-*.zip"));
    }

    private static async Task<(HttpStatusCode Status, string Body)> Restore(HttpClient http, byte[] zip)
    {
        using var response = await http.PostAsync("/api/system/restore", new ByteArrayContent(zip));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact] // OPS-10
    public async Task A_restored_backup_replaces_the_data_on_the_next_start_and_the_old_data_is_saved()
    {
        var jar = new CookieContainer();
        string dir;
        await using (var app = new TestApp(settings: Sqlite) { MakesOwnKey = true, KeepConfigDir = true })
        {
            dir = app.ConfigDir;
            var http = app.Api(jar: jar);
            (await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "Backed up", enabled = false })).EnsureSuccessStatusCode();
            var zip = await http.GetByteArrayAsync("/api/system/backup");
            (await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "Added later", enabled = false })).EnsureSuccessStatusCode();
            File.WriteAllText(Path.Combine(dir, "data-protection", "key-of-now.xml"), "<key/>");
            var stopping = app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping;

            var (status, body) = await Restore(http, zip);

            Assert.True(status == HttpStatusCode.OK, body);
            Assert.True(SpinWait.SpinUntil(() => stopping.IsCancellationRequested, TimeSpan.FromSeconds(10)));
        }
        // What a database not closed cleanly leaves behind; it must not reach the restored one.
        File.WriteAllText(Path.Combine(dir, "rn-huntarr.db-wal"), "old");

        await using var again = new TestApp(settings: Sqlite, configDir: dir) { MakesOwnKey = true };
        var apps = await again.Api(signIn: false, jar).GetStringAsync("/api/status");

        Assert.Contains("Backed up", apps);
        Assert.DoesNotContain("Added later", apps);
        Assert.False(File.Exists(Path.Combine(dir, "data-protection", "key-of-now.xml")));
        Assert.Empty(Directory.GetDirectories(dir, "restore-*"));
        var saved = Assert.Single(Directory.GetFiles(Path.Combine(dir, "backups")));
        Assert.StartsWith("before-restore-", Path.GetFileName(saved));
        using var old = ZipFile.OpenRead(saved);
        Assert.Contains(old.Entries, e => e.FullName == "data-protection/key-of-now.xml");
    }

    [Fact] // OPS-10
    public void A_restore_cut_short_is_finished_by_the_next_start()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-restore-");
        try
        {
            // The database was already moved; the keys weren't.
            File.WriteAllText(Path.Combine(dir.FullName, "rn-huntarr.db"), "restored");
            File.WriteAllText(Path.Combine(dir.CreateSubdirectory("data-protection").FullName, "key-old.xml"), "");
            File.WriteAllText(Path.Combine(dir.CreateSubdirectory("restore-pending/data-protection").FullName, "key-new.xml"), "");
            dir.CreateSubdirectory("restore-unfinished-1");

            Assert.True(Backup.ApplyRestore(dir.FullName));

            Assert.Equal("restored", File.ReadAllText(Path.Combine(dir.FullName, "rn-huntarr.db")));
            Assert.Equal("key-new.xml", Assert.Single(dir.GetDirectories()).GetFiles().Single().Name);
            Assert.False(Backup.ApplyRestore(dir.FullName));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact] // OPS-10
    public async Task A_file_that_cannot_be_restored_is_refused_and_changes_nothing()
    {
        await using var app = new TestApp(settings: Sqlite);
        var http = app.Api();
        var good = await http.GetByteArrayAsync("/api/system/backup");
        var file = Path.GetTempFileName();
        byte[] Zip(byte[] db)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            using (var entry = zip.CreateEntry("rn-huntarr.db").Open()) entry.Write(db);
            return stream.ToArray();
        }
        byte[] Database(string sql)
        {
            using (var db = new SqliteConnection($"Data Source={file};Pooling=False"))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
            return File.ReadAllBytes(file);
        }

        var other = Zip(Database("CREATE TABLE notes (id INTEGER)"));
        using (var zip = new ZipArchive(new MemoryStream(good))) zip.GetEntry("rn-huntarr.db")!.ExtractToFile(file, overwrite: true);
        var newer = Zip(Database("INSERT INTO __EFMigrationsHistory VALUES ('99990101000000_Future', '99.0.0')"));
        File.Delete(file);
        foreach (var (zip, error) in new[] { ("not a zip"u8.ToArray(), "can't be read"), (Zip("not a database"u8.ToArray()), "can't be read"),
            (other, "isn't an RnHuntarr backup"), (newer, "newer version") })
        {
            var (status, body) = await Restore(http, zip);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains(error, System.Text.Json.Nodes.JsonNode.Parse(body)!["error"]!.GetValue<string>());
        }

        Assert.Empty(Directory.GetDirectories(app.ConfigDir, "restore-*"));
        Assert.False(Directory.Exists(Path.Combine(app.ConfigDir, "backups")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Restore(app.Api(signIn: false), good)).Status);
    }

    [Fact]
    public async Task On_MariaDB_a_backup_that_cannot_reach_it_says_so_and_nothing_is_restored()
    {
        var maria = DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["DB_ENGINE"] = "mariadb", ["DB_CONNECTION_STRING"] = "Server=127.0.0.1;Port=1;Database=x;User=x;Password=x" }).Build(), ".");
        byte[] zip;
        await using (var other = new TestApp(settings: Sqlite)) zip = await other.Api().GetByteArrayAsync("/api/system/backup");
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton(maria)), settings: Sqlite);

        using var response = await app.Api().GetAsync("/api/system/backup");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); // OPS-13, DB-14
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Restore(app.Api(), zip)).Status);
        Assert.Empty(Directory.GetDirectories(app.ConfigDir, "restore-*"));
        Assert.Equal(("error", "The backup failed: RnHuntarr can't reach its database."), Backup.Save(maria, new AppPaths(app.ConfigDir), TimeProvider.System, 7, ""));
        Assert.Empty(Directory.GetFiles(Path.Combine(app.ConfigDir, "backups")));
    }
}
