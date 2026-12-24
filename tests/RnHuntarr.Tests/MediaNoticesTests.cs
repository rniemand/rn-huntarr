using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>NOTIFY-12/13/19: "ready to watch" and "new this week", seen as webhook posts, on a fake clock.</summary>
public sealed class MediaNoticesTests : IAsyncLifetime
{
    private const string Hook = "https://hooks.example/in", Key = "0123456789abcdef0123456789abcdef";
    // a Wednesday
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly List<JsonObject> _sonarr = [], _radarr = [];
    private bool _down;

    public MediaNoticesTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(!path.StartsWith("history/since?", StringComparison.Ordinal) ? Status(HttpStatusCode.NoContent)
            : _down && path.Contains("include") ? Status(HttpStatusCode.ServiceUnavailable)
            : Json(new JsonArray([.. (path.Contains("includeMovie") ? _radarr : path.Contains("includeSeries") ? _sonarr : [.. _sonarr, .. _radarr]).Select(e => e.DeepClone())]).ToJsonString()));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private MediaNotices Notices => _app.Services.GetRequiredService<MediaNotices>();
    private HistoryWatcher Watcher => _app.Services.GetServices<IHostedService>().OfType<HistoryWatcher>().Single();

    /// <summary>A target for both events and the apps; the loops are stopped, so only the test looks.</summary>
    private async Task Setup(params string[] apps)
    {
        await _app.Stopped<HistoryWatcher>();
        await _app.Stopped<MediaNotices>();
        using (var res = await _http.PostAsJsonAsync("/api/notifications/targets", new { name = "Hook", kind = "webhook", url = Hook, events = new[] { "media_ready", "weekly_summary" } }))
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await Save(new { public_url = "https://rn.example/" });
        foreach (var app in apps)
            using (var res = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", new { name = app == "sonarr" ? "TV" : "Films", api_url = $"http://{app}:1234", api_key = Key }))
                Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        await Look();
    }

    private async Task Save(object general)
    {
        using var res = await _http.PutAsJsonAsync("/api/settings/general", general);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task Look()
    {
        await Watcher.Check(CancellationToken.None);
        await Notices.Check(CancellationToken.None);
    }

    private async Task Pass(int minutes)
    {
        for (var i = 0; i < minutes; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            await Look();
        }
    }

    private List<JsonNode> Sent() => [.. _app.Arr.Requests.Where(r => r.Url == Hook).Select(r => JsonNode.Parse(r.Body!)!)];

    private async Task<List<JsonNode>> Sent(int count)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); Sent().Count < count && DateTime.UtcNow < until;) await Task.Delay(20);
        await Task.Delay(100); // nor any more than that
        Assert.Equal(count, Sent().Count);
        return Sent();
    }

    private static string Text(JsonNode m, string key) => m[key]!.GetValue<string>();

    private JsonObject Episode(int id, int number, string type = "downloadFolderImported", string? reason = null, int series = 1, string show = "Severance", DateTimeOffset? at = null)
    {
        var e = new JsonObject
        {
            ["eventType"] = type, ["date"] = (at ?? _clock.GetUtcNow()).ToString("o"), ["seriesId"] = series, ["episodeId"] = id,
            ["series"] = new JsonObject { ["title"] = show }, ["episode"] = new JsonObject { ["seasonNumber"] = 2, ["episodeNumber"] = number, ["title"] = $"Part {number}" },
            ["data"] = reason is null ? new JsonObject() : new JsonObject { ["reason"] = reason },
        };
        _sonarr.Add(e);
        return e;
    }

    private void Movie(int id, string title, string type = "downloadFolderImported", string? reason = null, DateTimeOffset? at = null) => _radarr.Add(new JsonObject
    {
        ["eventType"] = type, ["date"] = (at ?? _clock.GetUtcNow()).ToString("o"), ["movieId"] = id, ["movie"] = new JsonObject { ["title"] = title, ["year"] = 2021 },
        ["data"] = reason is null ? new JsonObject() : new JsonObject { ["reason"] = reason },
    });

    [Fact]
    public async Task One_episode_is_named_and_sent_once_after_a_pause()
    {
        await Setup("sonarr");
        _clock.Advance(TimeSpan.FromMinutes(1));
        Episode(10, 1);
        await Look();
        await Pass(4);
        await Sent(0);
        await Pass(10); // the history keeps answering with it
        var m = (await Sent(1))[0];
        Assert.Equal(("media_ready", "Severance S02E01 is ready to watch", "Part 1"), (Text(m, "event"), Text(m, "title"), Text(m, "body")));
        Assert.StartsWith("https://rn.example/media/show/", Text(m, "link"));
        Assert.EndsWith("/1", Text(m, "link"));
        Assert.Equal("TV", m["instance"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_season_arriving_slowly_is_one_message_but_waits_no_longer_than_half_an_hour()
    {
        await Setup("sonarr");
        for (var n = 1; n <= 12; n++) // one every 4 minutes: never a pause
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Episode(10 + n, n);
            await Look();
            await Pass(3);
        }
        var first = (await Sent(1))[0];
        Assert.Equal("Severance: 8 episodes are ready to watch", Text(first, "title"));
        Assert.StartsWith("S02E01: Part 1\nS02E02: Part 2", Text(first, "body"));
        await Pass(6);
        Assert.Equal("Severance: 4 episodes are ready to watch", Text((await Sent(2)).Single(m => !Text(m, "title").Contains('8')), "title"));
    }

    [Fact]
    public async Task Upgrades_and_files_deleted_again_are_not_new()
    {
        await Setup("radarr");
        _clock.Advance(TimeSpan.FromMinutes(1));
        Movie(5, "Dune", "movieFileDeleted", "Upgrade", _clock.GetUtcNow().AddMinutes(-10));
        Movie(5, "Dune");
        Movie(6, "Arrival");
        await Look();
        _clock.Advance(TimeSpan.FromMinutes(1));
        Movie(6, "Arrival", "movieFileDeleted", "Manual");
        await Pass(8);
        await Sent(0);

        Movie(7, "Amélie");
        await Pass(8);
        var m = (await Sent(1))[0];
        Assert.Equal(("Amélie (2021) is ready to watch", "Downloaded by Films."), (Text(m, "title"), Text(m, "body")));
        Assert.Contains("/media/movie/", Text(m, "link"));
    }

    [Fact]
    public async Task An_app_that_cannot_be_asked_is_tried_again()
    {
        await Setup("radarr");
        _clock.Advance(TimeSpan.FromMinutes(1));
        Movie(5, "Dune");
        Movie(6, "Arrival");
        await Look();
        _down = true;
        await Pass(10);
        await Sent(0);
        _down = false;
        await Pass(1);
        var m = (await Sent(1))[0];
        Assert.Equal(("2 movies are ready to watch", "Dune (2021)\nArrival (2021)", "https://rn.example/media"), (Text(m, "title"), Text(m, "body"), Text(m, "link")));
    }

    private async Task<DateTimeOffset> Friday()
    {
        var due = MediaNotices.LastDue(Start.AddDays(7), 5, 17, _clock.LocalTimeZone);
        _clock.Advance(due - _clock.GetUtcNow() - TimeSpan.FromMinutes(1));
        await Notices.Check(CancellationToken.None);
        return due;
    }

    [Fact]
    public async Task The_week_is_sent_once_at_its_hour_without_upgrades_or_older_ones()
    {
        await Setup("sonarr", "radarr");
        Episode(10, 1);
        Episode(11, 2);
        Episode(20, 1, series: 2, show: "Andor");
        Episode(30, 1, series: 3, show: "Old show", at: Start.AddDays(-9));
        Movie(5, "Dune");
        Movie(6, "Upgraded", "movieFileDeleted", "Upgrade");
        Movie(6, "Upgraded");
        await Friday();
        await Sent(0);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Notices.Check(CancellationToken.None);
        var m = (await Sent(1))[0];
        Assert.Equal(("weekly_summary", "New this week: 3 episodes, 1 movie", "Dune (2021)\nAndor: 1 episode\nSeverance: 2 episodes"),
            (Text(m, "event"), Text(m, "title"), Text(m, "body")));

        await Save(new { weekly_summary_day = 5 }); // a save keeps when it was last sent
        _clock.Advance(TimeSpan.FromMinutes(1));
        await Notices.Check(CancellationToken.None);
        await Save(new { weekly_summary_hour = 16 }); // moved to an hour that has passed
        await Notices.Check(CancellationToken.None);
        await Sent(1);
    }

    [Theory] // NOTIFY-14
    [InlineData(true, "New this week: 1 movie", "Dune (2021)\n\n", "https://rn.example/media")]
    [InlineData(false, "Nothing new this week", "", "https://rn.example/history")]
    public async Task The_week_tells_what_the_hunts_did(bool arrived, string title, string before, string link)
    {
        await Setup("radarr");
        await Friday();
        _clock.Advance(TimeSpan.FromMinutes(1));
        var now = _clock.GetUtcNow();
        if (arrived) Movie(1, "Dune", at: now.AddDays(-1));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            void Searched(string name, double daysAgo, string operation = "missing", bool imported = false, bool failed = false) => db.History.Add(new()
            {
                DisplayName = name, EntityKey = "movie:1", App = "radarr", Operation = operation, ResultTracked = true, Timestamp = now.UtcDateTime.AddDays(-daysAgo),
                GrabbedAt = imported || failed ? now.UtcDateTime : null, ImportedAt = imported ? now.UtcDateTime : null, FailedAt = failed ? now.UtcDateTime : null,
            });
            Searched("Too old", 7.5, failed: true);
            Searched("Dune", 2, imported: true);
            Searched("Saved in the end", 3, imported: true, failed: true);
            for (var i = 1; i <= 7; i++) Searched($"F{i}", i / 10.0, failed: true);
            Searched("F1", 1, failed: true); // the same one again
            Searched("Heat", 4, "upgrade");
            await db.SaveChangesAsync();
        }

        await Notices.Check(CancellationToken.None);

        var m = (await Sent(1)).Single();
        Assert.Equal((title, before + "Hunting: 10 searches for missing items (2 imported), 1 search for upgrades (0 imported).\nFailed downloads: F1, F2, F3, F4, F5 and 2 more.", link),
            (Text(m, "title"), Text(m, "body"), Text(m, "link")));
    }

    [Fact]
    public async Task An_unreachable_app_is_left_out_of_the_week_after_an_hour_and_an_empty_week_is_not_sent()
    {
        await Setup("sonarr");
        await Friday();
        _down = true;
        _clock.Advance(TimeSpan.FromMinutes(30));
        await Notices.Check(CancellationToken.None);
        using (var scope = _app.Services.CreateScope())
            Assert.Null((await scope.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().SingleAsync()).WeeklySummaryAt); // still to do
        _clock.Advance(TimeSpan.FromMinutes(40));
        await Notices.Check(CancellationToken.None);
        using (var scope = _app.Services.CreateScope())
            Assert.NotNull((await scope.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().SingleAsync()).WeeklySummaryAt);
        await Sent(0);
    }

    [Theory]
    [InlineData("2026-12-18T17:00:00Z", 5, 17, "2026-12-18T17:00:00Z")]
    [InlineData("2026-12-18T16:59:00Z", 5, 17, "2026-12-11T17:00:00Z")]
    [InlineData("2026-12-20T00:30:00Z", 0, 0, "2026-12-20T00:00:00Z")]
    [InlineData("2026-12-19T12:00:00Z", 0, 0, "2026-12-13T00:00:00Z")]
    public void The_last_due_time_is_never_ahead(string now, int day, int hour, string due) =>
        Assert.Equal(DateTimeOffset.Parse(due), MediaNotices.LastDue(DateTimeOffset.Parse(now), day, hour, TimeZoneInfo.Utc));

    [Theory]
    [InlineData("weekly_summary_day", 7)]
    [InlineData("weekly_summary_hour", 24)]
    public async Task The_day_and_hour_are_checked(string key, int value)
    {
        using var res = await _http.PutAsJsonAsync("/api/settings/general", new Dictionary<string, int> { [key] = value });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact] // a header takes only ASCII
    public void An_accented_title_reaches_ntfy()
    {
        using var req = NotifySenders.Request(new() { Kind = NotifyKind.Ntfy, Url = "https://ntfy.sh/t" },
            new(NotifyEvents.MediaReady, NotifyLevel.Info, "Amélie is ready to watch", "x", null, null, Start));
        var title = req.Headers.GetValues("Title").Single();
        Assert.StartsWith("=?UTF-8?B?", title);
        Assert.Equal("Amélie is ready to watch", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(title[10..^2])));
    }

    [Fact] // REQ-11
    public async Task Whoever_asked_is_told_once_also_when_nobody_wants_the_other_message()
    {
        await Setup("radarr", "sonarr");
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "movie/7" => Task.FromResult(Json("""{"tmdbId": 949}""")),
            "series/1" => Task.FromResult(Json("""{"tvdbId": 500}""")),
            _ => respond(path, ct),
        };
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        db.NotificationTargets.RemoveRange(db.NotificationTargets);
        var (films, tv, user) = (db.Instances.Single(i => i.App == ArrApp.Radarr).Id, db.Instances.Single(i => i.App == ArrApp.Sonarr).Id, db.Users.First().Id);
        MediaRequest Request(Guid instance, ArrApp app, int key, string? seasons = null) => new() { UserId = user, InstanceId = instance, App = app, Key = key, Title = $"T{key}", Seasons = seasons, Approved = true, CreatedAt = DateTime.UtcNow };
        db.MediaRequests.AddRange(Request(films, ArrApp.Radarr, 949), Request(films, ArrApp.Radarr, 950), Request(tv, ArrApp.Sonarr, 500, "1,3"));
        db.PushSubscriptions.Add(new() { UserId = user, Endpoint = "https://fcm.googleapis.com/x", EndpointHash = "h", P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", Auth = "BTBZMqHH6r4Tts7J_aSIgg", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        _clock.Advance(TimeSpan.FromMinutes(1));
        Movie(7, "Heat");
        Episode(10, 1); // of season 2, which nobody asked for
        await Look();
        await Pass(10);
        int Pushed() => _app.Arr.Requests.Count(r => r.Url == "https://fcm.googleapis.com/x");
        for (var i = 0; i < 200 && Pushed() == 0; i++) await Task.Delay(25);
        Movie(7, "Heat"); // an upgrade
        await Pass(10);
        await Task.Delay(100);
        Assert.Equal(1, Pushed());
        db.ChangeTracker.Clear();
        Assert.Equal([949], db.MediaRequests.Where(r => r.Told).Select(r => r.Key));
        await Sent(0);
    }

    [Fact] // NOTIFY-17
    public async Task Followers_hear_of_a_new_episode_but_not_those_it_is_not_for()
    {
        await Setup("sonarr");
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "series/1" ? Task.FromResult(Json("""{"id": 1, "title": "Show", "tvdbId": 500, "certification": "TV-MA"}""")) : respond(path, ct);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        db.NotificationTargets.RemoveRange(db.NotificationTargets);
        var tv = db.Instances.Single(i => i.App == ArrApp.Sonarr).Id;
        foreach (var (name, age) in new (string, int?)[] { ("grown", null), ("child", 10) }) db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = age, PasswordHash = "x" });
        await db.SaveChangesAsync();
        foreach (var u in db.Users.Where(u => u.Role == UserRole.User).ToList())
        {
            db.FollowedShows.Add(new() { UserId = u.Id, InstanceId = tv, SeriesId = 1 });
            db.PushSubscriptions.Add(new() { UserId = u.Id, Endpoint = $"https://fcm.googleapis.com/{u.Username}", EndpointHash = u.Username, Auth = "BTBZMqHH6r4Tts7J_aSIgg",
                P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" });
        }
        await db.SaveChangesAsync();

        _clock.Advance(TimeSpan.FromMinutes(1));
        Episode(10, 1);
        await Look();
        await Pass(10);
        List<string> Pushed() => [.. _app.Arr.Requests.Select(r => r.Url).Where(u => u.StartsWith("https://fcm.googleapis.com/", StringComparison.Ordinal))];
        for (var i = 0; i < 200 && Pushed().Count == 0; i++) await Task.Delay(25);
        await Task.Delay(100);
        Assert.Equal(["https://fcm.googleapis.com/grown"], Pushed());
    }

    [Fact] // NOTIFY-20
    public async Task Who_waits_for_a_movie_hears_of_it_once()
    {
        await Setup("radarr");
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        db.NotificationTargets.RemoveRange(db.NotificationTargets);
        var radarr = db.Instances.Single(i => i.App == ArrApp.Radarr).Id;
        db.Users.Add(new() { Username = "waits", Role = UserRole.User, PasswordHash = "x" });
        await db.SaveChangesAsync();
        var user = db.Users.Single(u => u.Username == "waits").Id;
        foreach (var film in new[] { 7, 8 }) db.FollowedShows.Add(new() { UserId = user, InstanceId = radarr, SeriesId = film });
        db.PushSubscriptions.Add(new() { UserId = user, Endpoint = "https://fcm.googleapis.com/waits", EndpointHash = "waits", Auth = "BTBZMqHH6r4Tts7J_aSIgg",
            P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" });
        await db.SaveChangesAsync();
        int Pushed() => _app.Arr.Requests.Count(r => r.Url == "https://fcm.googleapis.com/waits");

        _clock.Advance(TimeSpan.FromMinutes(1));
        Movie(7, "Heat");
        await Look();
        await Pass(10);
        for (var i = 0; i < 200 && Pushed() == 0; i++) await Task.Delay(25);
        db.ChangeTracker.Clear();
        Assert.Equal([8], db.FollowedShows.Select(f => f.SeriesId)); // the other one is still waited for
        Movie(7, "Heat"); // an upgrade
        await Look();
        await Pass(10);
        await Task.Delay(100);
        Assert.Equal(1, Pushed());
    }

    [Fact] // NOTIFY-19, REQ-23
    public async Task Followers_of_an_artist_and_who_asked_hear_of_a_new_album_once()
    {
        const string Mbid = "b1392450-e666-3926-a536-22c65f834433";
        await Setup("lidarr");
        List<JsonObject> imports = [];
        void Track(int album, string title) => imports.Add(new()
        {
            ["eventType"] = "trackFileImported", ["date"] = _clock.GetUtcNow().ToString("o"), ["artistId"] = 4, ["albumId"] = album, ["trackId"] = album * 100 + imports.Count,
            ["artist"] = new JsonObject { ["artistName"] = "Radiohead" }, ["album"] = new JsonObject { ["title"] = title }, ["track"] = new JsonObject { ["title"] = "T" }, ["data"] = new JsonObject(),
        });
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path.StartsWith("history/since?", StringComparison.Ordinal) ? Task.FromResult(Json(new JsonArray([.. imports.Select(e => e.DeepClone())]).ToJsonString()))
            : path.StartsWith("album/", StringComparison.Ordinal) ? Task.FromResult(Json($$"""{"foreignAlbumId": "{{(path == "album/6" ? Mbid : "x")}}", "artist": {"foreignArtistId": "y"} }""")) : respond(path, ct);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var lidarr = db.Instances.Single(i => i.App == ArrApp.Lidarr).Id;
        foreach (var name in new[] { "follows", "asked", "neither" }) db.Users.Add(new() { Username = name, Role = UserRole.User, PasswordHash = "x" });
        await db.SaveChangesAsync();
        int User(string name) => db.Users.Single(u => u.Username == name).Id;
        foreach (var u in db.Users.Where(u => u.Role == UserRole.User).ToList())
            db.PushSubscriptions.Add(new() { UserId = u.Id, Endpoint = $"https://fcm.googleapis.com/{u.Username}", EndpointHash = u.Username, Auth = "BTBZMqHH6r4Tts7J_aSIgg",
                P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" });
        db.FollowedShows.Add(new() { UserId = User("follows"), InstanceId = lidarr, SeriesId = 4 });
        db.MediaRequests.Add(new() { UserId = User("asked"), InstanceId = lidarr, App = ArrApp.Lidarr, Mbid = Mbid, Artist = "Radiohead", Title = "OK Computer", Approved = true, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        List<string> Pushed() => [.. _app.Arr.Requests.Select(r => r.Url).Where(u => u.StartsWith("https://fcm.googleapis.com/", StringComparison.Ordinal)).Select(u => u.Split('/')[^1]).Order()];
        async Task<List<string>> Told(int count)
        {
            for (var i = 0; i < 200 && Pushed().Count < count; i++) await Task.Delay(25);
            await Task.Delay(100);
            return Pushed();
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        for (var n = 0; n < 3; n++) Track(6, "OK Computer");
        await Look();
        await Pass(12);
        Assert.Equal(["asked", "follows"], await Told(2));
        Track(7, "Kid A"); // which nobody asked for
        await Pass(12);
        Assert.Equal(["asked", "follows", "follows"], await Told(3));
        await Sent(0); // an admin's "ready to watch" is for movies and shows
    }
}
