using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Engine;

namespace RnHuntarr.Tests;

/// <summary>OPS-08: GET /api/system/backup. OPS-09: the backup schedule. OPS-10, 14: POST /api/system/restore and the start after it. OPS-11/12: the saved backups. OPS-15: before an update.</summary>
public sealed class BackupTests
{
    [Fact] // OPS-08
    public async Task A_backup_has_the_data_and_the_keys()
    {
        await using var app = new TestApp { MakesOwnKey = true };

        using var response = await app.Api().GetAsync("/api/system/backup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Matches(@"^""?rn-huntarr-\d+\.\d+\.\d+-\d{4}-\d\d-\d\d\.zip""?$", response.Content.Headers.ContentDisposition!.FileName);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        Assert.Contains(zip.Entries, e => e.FullName == "manifest.json");
        Assert.Contains(zip.Entries, e => e.FullName == "data/user.jsonl");
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("data-protection/key-"));
        Assert.All(zip.Entries, e => Assert.Matches(@"^(manifest\.json|data/[a-z_]+\.jsonl|data-protection/key-[^/]+\.xml)$", e.FullName));
    }

    [Fact] // OPS-09
    public async Task A_schedule_saves_backups_and_keeps_the_newest_seven()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock);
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
        using (var zip = ZipFile.OpenRead(Path.Combine(folder, saved))) Assert.Contains(zip.Entries, e => e.FullName == "manifest.json" && e.Length > 0);
        Assert.Contains($"Saved {saved}", await http.GetStringAsync("/api/schedules/history"));
    }

    private static readonly DatabaseConfig Unreachable = DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["DB_CONNECTION_STRING"] = "Server=127.0.0.1;Port=1;Database=x;User=x;Password=x" }).Build(), ".");

    [Fact] // OPS-09
    public void A_failed_backup_says_so_and_leaves_the_earlier_ones()
    {
        var dir = Directory.CreateTempSubdirectory("rnh-backup-");
        try
        {
            var folder = dir.CreateSubdirectory("backups").FullName;
            for (var day = 1; day <= 9; day++) File.WriteAllText(Path.Combine(folder, $"rn-huntarr-0.2.1-2026-12-0{day}-0300.zip"), "");

            var (status, message) = Backup.Save(Unreachable, new AppPaths(dir.FullName), TimeProvider.System, 7, "");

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
        await using var app = new TestApp(clock: clock);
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
        await using var app = new TestApp(clock: clock);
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
        await using var app = new TestApp();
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
        await using var app = new TestApp(clock: clock);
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
        await using var app = new TestApp();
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
        Assert.Equal(zip, await File.ReadAllBytesAsync(Path.Combine(app.ConfigDir, "restore-pending", "backup.zip")));
        Assert.True(File.Exists(Path.Combine(folder, "new.zip"))); // still there to restore again
        Assert.Equal(Path.GetFileName(Assert.Single(Directory.GetFiles(folder, "before-restore-*.zip"))), await File.ReadAllTextAsync(Path.Combine(app.ConfigDir, "restore-pending", "before.txt")));
    }

    private static async Task<(HttpStatusCode Status, string Body)> Restore(HttpClient http, byte[] zip)
    {
        using var response = await http.PostAsync("/api/system/restore", new ByteArrayContent(zip));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task Add(HttpClient http, string name) => (await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name, enabled = false })).EnsureSuccessStatusCode();
    private static string[] Keys(string dir) => [.. Directory.GetFiles(Path.Combine(dir, "data-protection")).Select(f => Path.GetFileName(f)!).Order()];

    /// <summary>An install that was told to restore a backup, and has stopped. "Backed up" is in the backup, "Added later" only in the data of now.</summary>
    private sealed record Told(string Dir, DatabaseConfig Database, CookieContainer Jar)
    {
        public string Pending => Path.Combine(Dir, "restore-pending");
        public string Before => Assert.Single(Directory.GetFiles(Path.Combine(Dir, "backups"), "before-restore-*.zip"));
        public string? Apply(DatabaseConfig? database = null) => Backup.ApplyRestore(database ?? Database, new AppPaths(Dir), NullLogger.Instance);

        /// <summary>Starts it again, for good: <paramref name="restored"/> or the data of now, signed in as before, and nothing left to restore.</summary>
        public async Task Starts(bool restored, string? problem)
        {
            await using var app = new TestApp(configDir: Dir) { MakesOwnKey = true };
            var http = app.Api(signIn: false, Jar);
            var apps = await http.GetStringAsync("/api/status");
            Assert.Contains("Backed up", apps);
            Assert.Equal(!restored, apps.Contains("Added later"));
            var said = (string?)JsonNode.Parse(await http.GetStringAsync("/api/system/info"))!["restore_problem"];
            if (problem is null) Assert.Null(said); else Assert.Contains(problem, said);
            Assert.Empty(Directory.GetDirectories(Dir, "restore-*"));
            await Add(http, "After the restart"); // ids go on
        }
    }

    private static async Task<Told> ToldToRestore()
    {
        var jar = new CookieContainer();
        await using var app = new TestApp { MakesOwnKey = true, KeepConfigDir = true };
        var http = app.Api(jar: jar);
        await Add(http, "Backed up");
        var zip = await http.GetByteArrayAsync("/api/system/backup");
        await Add(http, "Added later");
        File.WriteAllText(Path.Combine(app.ConfigDir, "data-protection", "key-0f0f.xml"), "<key/>");
        var stopping = app.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping;
        var database = app.Services.GetRequiredService<DatabaseConfig>(); // now: once it stops, its services are gone
        var (status, body) = await Restore(http, zip);
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.True(SpinWait.SpinUntil(() => stopping.IsCancellationRequested, TimeSpan.FromSeconds(10)));
        return new(app.ConfigDir, database, jar);
    }

    /// <summary>Passes every check, and MariaDB refuses its last table.</summary>
    private static void Spoil(string zip)
    {
        var bad = DatabaseDumpTests.Changed(new MemoryStream(File.ReadAllBytes(zip)), "data/user.jsonl", text =>
        {
            var changed = Regex.Replace(text, @"\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{6}", "not a date");
            Assert.NotEqual(text, changed);
            return changed;
        });
        File.WriteAllBytes(zip, bad.ToArray());
    }

    [Fact] // OPS-10, OPS-14
    public async Task A_restored_backup_replaces_the_data_on_the_next_start_and_the_old_data_is_saved()
    {
        var told = await ToldToRestore();
        using (var old = ZipFile.OpenRead(told.Before)) Assert.Contains(old.Entries, e => e.FullName == "data-protection/key-0f0f.xml");

        Assert.Null(told.Apply());

        Assert.DoesNotContain("key-0f0f.xml", Keys(told.Dir));
        await told.Starts(restored: true, problem: null);
    }

    [Fact] // OPS-14
    public async Task A_restore_that_fails_puts_the_data_from_before_back()
    {
        var told = await ToldToRestore();
        var keys = Keys(told.Dir);
        Spoil(Path.Combine(told.Pending, "backup.zip"));

        var problem = told.Apply();

        Assert.Contains("not a date", problem);
        Assert.EndsWith(". Your data from before was put back.", problem);
        Assert.Equal(keys, Keys(told.Dir));
        await told.Starts(restored: false, problem: null);
    }

    [Fact] // OPS-14: with the page told so
    public async Task A_backup_damaged_since_it_was_sent_is_not_restored()
    {
        var told = await ToldToRestore();
        File.WriteAllText(Path.Combine(told.Pending, "backup.zip"), "half of it");
        await told.Starts(restored: false, problem: "Your data from before was put back.");
    }

    [Fact] // OPS-14
    public async Task When_the_data_from_before_cannot_be_put_back_either_it_stops_and_keeps_both()
    {
        var told = await ToldToRestore();
        var (backup, before) = (Path.Combine(told.Pending, "backup.zip"), told.Before);
        var good = File.ReadAllBytes(before);
        Spoil(backup);
        Spoil(before);

        var message = Assert.Throws<DatabaseConfigException>(() => told.Apply()).Message;

        Assert.Contains(backup, message);
        Assert.Contains(before, message);
        Assert.True(File.Exists(backup) && File.Exists(before));
        File.WriteAllBytes(before, good); // the next start tries again
        await told.Starts(restored: false, problem: "Your data from before was put back.");
    }

    [Fact] // OPS-14
    public async Task A_restore_waits_for_a_database_that_is_away()
    {
        var told = await ToldToRestore();
        Assert.Contains("The next start begins again", Assert.Throws<DatabaseConfigException>(() => told.Apply(Unreachable)).Message);
        Assert.True(File.Exists(Path.Combine(told.Pending, "backup.zip")));
        await told.Starts(restored: true, problem: null);
    }

    [Theory] // OPS-14
    [InlineData("DROP TABLE `__EFMigrationsHistory`, `history`")] // while dropping the tables
    [InlineData("DELETE FROM `user`; DELETE FROM `general_settings`")] // before the rows were in
    public async Task A_restore_cut_short_is_done_again_by_the_next_start(string leftBy)
    {
        var told = await ToldToRestore();
        await using (var db = told.Database.Open()) await db.Database.ExecuteSqlRawAsync(leftBy);
        Directory.CreateDirectory(Path.Combine(told.Dir, "restore-unfinished-1"));
        await told.Starts(restored: true, problem: null);
    }

    [Fact] // OPS-14
    public async Task A_restore_an_older_version_left_changes_nothing()
    {
        var told = await ToldToRestore();
        Directory.Delete(told.Pending, recursive: true);
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(told.Pending).FullName, "rn-huntarr.db"), "old");
        await told.Starts(restored: false, problem: "Nothing was changed.");
    }

    [Theory] // OPS-15
    [InlineData(1)]
    [InlineData(int.MaxValue)] // from the first version with MariaDB
    public async Task An_update_saves_the_tables_as_they_were_and_keeps_the_newest_three(int behind)
    {
        var name = $"rnh_update_{Guid.NewGuid():N}"[..30];
        var dir = Directory.CreateTempSubdirectory("rnh-update-").FullName;
        try
        {
            var config = DatabaseConfig.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["DB_CONNECTION_STRING"] = await MariaDb.ConnectionString(name) }).Build(), dir);
            Directory.CreateDirectory(Path.Combine(dir, "data-protection"));
            await using var db = config.Open();
            config.Migrate(db, NullLogger.Instance, beforeUpdate: () => Assert.Fail("a new install has nothing to back up"));
            await db.Database.EnsureDeletedAsync();
            var migrations = db.Database.GetMigrations().ToList();
            var at = migrations[^(Math.Min(behind, migrations.Count - 1) + 1)];
            await db.Database.MigrateAsync(at);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO schedules (id, hour, minute, days, action, target, enabled, last_fired_on, created_at) VALUES ('5f0c1b8e-0000-4000-8000-000000000abc', 3, 0, '[]', 'backup', 'global', 1, '2026-12-17', '2026-12-17 13:45:12.123456')");
            var folder = Directory.CreateDirectory(Path.Combine(dir, "backups")).FullName;
            for (var i = 1; i <= Backup.KeepUpdates; i++)
            {
                var old = Path.Combine(folder, $"before-update-to-0.1.{i}-2026-01-0{i}-000000.zip");
                File.WriteAllText(old, "");
                File.SetLastWriteTimeUtc(old, new DateTime(2026, 1, i, 0, 0, 0, DateTimeKind.Utc));
            }

            void Update() => config.Migrate(db, NullLogger.Instance, beforeUpdate: () => Assert.Null(Backup.BeforeUpdate(config, new AppPaths(dir), TimeProvider.System, NullLogger.Instance)));
            Update();
            Update();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(Backup.KeepUpdates, Directory.GetFiles(folder).Length);
            Assert.DoesNotContain(Directory.GetFiles(folder), f => f.Contains("to-0.1.1-")); // the oldest went
            using var zip = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(folder), f => !f.Contains("to-0.1.")));
            using (var manifest = zip.GetEntry("manifest.json")!.Open()) Assert.Equal(at, (string?)JsonNode.Parse(manifest)!["migration"]);
            using (var schedules = new StreamReader(zip.GetEntry("data/schedules.jsonl")!.Open())) Assert.Contains("2026-12-17 13:45:12.123456", await schedules.ReadToEndAsync());
            Assert.Null(DatabaseDump.Check(zip, db));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            await MariaDb.Drop(name);
        }
    }

    [Fact] // OPS-10, OPS-18
    public async Task A_file_that_cannot_be_restored_is_refused_and_changes_nothing()
    {
        await using var app = new TestApp();
        var http = app.Api();
        var good = await http.GetByteArrayAsync("/api/system/backup");
        byte[] With(string file, string? text) => DatabaseDumpTests.Changed(new MemoryStream(good), file, _ => text).ToArray();
        static byte[] Zip(string file)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create)) zip.CreateEntry(file);
            return stream.ToArray();
        }

        foreach (var (zip, error) in new[] { ("not a zip"u8.ToArray(), "can't be read"), (Zip("notes.txt"), "isn't an RnHuntarr backup"),
            (Zip("rn-huntarr.db"), $"Start version {DatabaseConfig.LastSqliteVersion} with an empty MariaDB database"),
            (With("manifest.json", """{"format": 2, "version": "9.0.0", "migration": "x", "tables": {}}"""), "newer version"), (With("data/history.jsonl", null), "is damaged") })
        {
            var (status, body) = await Restore(http, zip);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains(error, JsonNode.Parse(body)!["error"]!.GetValue<string>());
        }

        Assert.Empty(Directory.GetDirectories(app.ConfigDir, "restore-*"));
        Assert.False(Directory.Exists(Path.Combine(app.ConfigDir, "backups")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Restore(app.Api(signIn: false), good)).Status);
    }

    [Fact]
    public async Task A_backup_that_cannot_reach_the_database_says_so_and_nothing_is_restored()
    {
        byte[] zip;
        await using (var other = new TestApp()) zip = await other.Api().GetByteArrayAsync("/api/system/backup");
        await using var app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton(Unreachable)));

        using var response = await app.Api().GetAsync("/api/system/backup");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); // OPS-13, DB-14
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Restore(app.Api(), zip)).Status);
        Assert.Empty(Directory.GetDirectories(app.ConfigDir, "restore-*"));
        Assert.Equal(("error", "The backup failed: RnHuntarr can't reach its database."), Backup.Save(Unreachable, new AppPaths(app.ConfigDir), TimeProvider.System, 7, ""));
        Assert.Empty(Directory.GetFiles(Path.Combine(app.ConfigDir, "backups")));
    }
}
