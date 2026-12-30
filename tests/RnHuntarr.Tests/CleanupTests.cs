using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CLEAN-01..06: what Clean up suggests, and what it leaves alone.</summary>
public sealed class CleanupTests : IAsyncLifetime
{
    private static readonly HashSet<int> None = [];
    private static readonly Instance I = new() { Id = Guid.NewGuid(), Name = "x" };
    private static DateTimeOffset Day(int day) => new(2026, 1, day, 0, 0, 0, TimeSpan.Zero);
    private static WatchProgress Row(int user, int item, bool watched, int day, int series = 0) =>
        new() { UserId = user, ItemId = item, SeriesId = series, Watched = watched, UpdatedAt = Day(day).UtcDateTime };
    private static RadarrMovieIn Movie(int id, bool file = true) =>
        new(id, $"m{id}", 2000, null, null, true, file, true, 1000, null, 0, file ? new(id, null, DateAdded: Day(2)) : null, null, Added: Day(1));
    private static SonarrSeries Show(int id, string status = "ended", int files = 2, DateTimeOffset? aired = null) =>
        new(id, $"s{id}", 2000, status, null, true, null, null, null, new(files, 3, 3, 5000), null, Added: Day(3), PreviousAiring: aired);

    [Fact]
    public void A_movie_is_watched_only_when_everyone_who_began_it_finished()
    {
        var found = CleanupPlan.Movies(I, null, [Movie(1), Movie(2), Movie(3), Movie(4, file: false), Movie(5)],
            [Row(1, 1, true, 10), Row(2, 1, true, 12), Row(1, 2, true, 10), Row(2, 2, false, 11), Row(1, 4, true, 9)], new HashSet<int> { 5 }, new HashSet<int> { 3 });
        Assert.Equal([("m1", "watched", Day(12), false), ("m2", "started", Day(11), false), ("m3", "unplayed", Day(2), true)],
            found.Select(t => (t.Title, t.Reason, t.Since!.Value, t.Kept)));
    }

    [Fact]
    public void A_show_is_watched_once_someone_saw_every_file_and_nobody_is_partway()
    {
        Dictionary<int, IReadOnlySet<int>> episodes = new() { [1] = new HashSet<int> { 10, 11 }, [2] = new HashSet<int> { 20, 21 }, [3] = new HashSet<int> { 30 } };
        var found = CleanupPlan.Shows(I, null, [Show(1), Show(2, "continuing"), Show(3), Show(4, aired: Day(20)), Show(5), Show(6, files: 0), Show(7)],
            [Row(1, 9, true, 5, 1), Row(1, 10, true, 6, 1), Row(1, 11, true, 7, 1), // 9's file is gone
             Row(1, 20, true, 6, 2), // a new episode came
             Row(1, 30, true, 6, 3), Row(2, 30, false, 8, 3),
             Row(1, 50, true, 6, 5)], // its episodes couldn't be read
            episodes, new HashSet<int> { 7 }, None);
        Assert.Equal([("s1", "watched", Day(7), false), ("s2", "started", Day(6), true), ("s3", "started", Day(8), false), ("s4", "unplayed", Day(20), false)],
            found.Select(t => (t.Title, t.Reason, t.Since!.Value, t.Continuing)));
        Assert.Equal((5000, 2), (found[0].Size, found[0].Files));
    }

    [Fact] // CLEAN-12
    public void The_rule_picks_what_was_finished_longest_ago_and_only_what_makes_room()
    {
        const long gb = 1L << 30;
        static CleanupTitle T(int id, int day, string path = "/a", string reason = "watched", bool continuing = false, bool kept = false) =>
            new("movie", I.Id, null, id, $"m{id}", 2000, reason, Day(day), 30 * gb, 1, continuing, kept, Path: $"{path}/m{id}/m.mkv");
        List<CleanupTitle> all = [T(1, 9), T(2, 3), T(3, 5), T(4, 2, "/b"), T(5, 1, reason: "started"), T(6, 1, reason: "unplayed"), T(7, 1, continuing: true), T(8, 1, kept: true), T(9, 20), T(10, 4)];
        List<int> Pick(params (string Path, long Free)[] low) => [.. CleanupPlan.Rule(all, Day(10), [.. low.Select(l => (I.Id, new Health.DiskFolder(l.Path, l.Free * gb, null, true)))], 50).Select(t => t.Id)];

        Assert.Equal([4, 2, 10, 3, 1], CleanupPlan.Rule(all, Day(10), null, 50).Select(t => t.Id));
        Assert.Empty(Pick());
        Assert.Equal([2, 10], Pick(("/a", 5))); // 50 more until it isn't low any more (55)
        Assert.Equal([4], Pick(("/b", 5))); // all there is on that one
        Assert.Equal([4, 2], Pick(("/a", 5), ("/b", 5))); // the same disk
    }

    [Fact] // CLEAN-12
    public async Task The_rule_gives_a_day_and_deletes_only_what_it_still_picks()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new TestApp(clock: clock);
        var http = app.Api();
        static string Movie(int id) => $$"""{"id": {{id}}, "title": "T{{id}}", "hasFile": true, "sizeOnDisk": 5}""";
        app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json($"[{string.Join(",", Enumerable.Range(1, 5).Select(Movie))}]"),
            ['m', 'o', 'v', 'i', 'e', '/', var n] => Json(Movie(n - '0')),
            _ => Json("[]"),
        });
        using var made = await http.PostAsJsonAsync("/api/apps/radarr/instances", new { name = "movies", api_url = "http://movies:1", api_key = "0123456789abcdef0123456789abcdef" });
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        async Task Change(Action<HuntarrDb> change)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            change(db);
            await db.SaveChangesAsync();
        }
        async Task<List<int>> Leaving()
        {
            List<int> found = [];
            await Change(db => found = [.. db.LeavingTitles.OrderBy(l => l.ItemId).Select(l => l.ItemId)]);
            return found;
        }
        Task Set(bool auto, bool lowOnly) => Change(db => // not by the API: the session ends as the days go by
        {
            var s = db.GeneralSettings.Single();
            (s.CleanupAuto, s.CleanupAutoLowOnly, s.CleanupAutoNotice) = (auto, lowOnly, 7);
        });
        List<string> Deleted() => [.. app.Arr.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Url.Split('?')[0].Split('/')[^1])];
        var job = app.Services.GetRequiredService<LeavingTitles>();
        await job.StopAsync(default);
        var now = clock.GetUtcNow().UtcDateTime;
        await Change(db =>
        {
            for (var n = 1; n <= 5; n++) db.WatchProgress.Add(new() { UserId = 1, InstanceId = id, ItemId = n, Watched = true, UpdatedAt = now.AddDays(n == 5 ? -5 : -100) });
        });

        await job.Pass(default);
        Assert.Empty(await Leaving()); // off by default
        var preview = JsonNode.Parse(await http.GetStringAsync("/api/cleanup/auto?days=90&lowOnly=false"))!;
        Assert.Equal((4, 0), (preview["titles"]!.AsArray().Count, preview["unknown"]!.AsArray().Count));
        preview = JsonNode.Parse(await http.GetStringAsync("/api/cleanup/auto?days=90&lowOnly=true"))!;
        Assert.Equal((0, "movies"), (preview["titles"]!.AsArray().Count, (string)preview["unknown"]![0]!)); // no free space known
        Assert.Empty(await Leaving()); // it only looked

        await Set(true, lowOnly: false);
        Assert.Equal(0, await job.Pass(default));
        Assert.Equal([1, 2, 3, 4], await Leaving());
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/cleanup/{id}/2/leaving")).StatusCode); // for good
        await job.Pass(default);
        Assert.Equal([1, 3, 4], await Leaving());
        await Change(db => db.WatchProgress.Single(p => p.ItemId == 3).UpdatedAt = now); // seen again

        clock.AdjustTime(clock.GetUtcNow().AddDays(8)); // moves no timers
        await Set(true, lowOnly: true);
        Assert.Equal(0, await job.Pass(default)); // whether the disk is low can't be said, so nothing goes
        Assert.Equal([1, 3, 4], await Leaving());
        await Set(false, lowOnly: true);
        await job.Pass(default);
        Assert.Empty(await Leaving());

        await Set(true, lowOnly: false);
        Assert.Equal(0, await job.Pass(default));
        clock.AdjustTime(clock.GetUtcNow().AddDays(7)); // moves no timers
        Assert.Equal(2, await job.Pass(default));
        Assert.Equal(["1", "4"], Deleted().Order());
    }

    private readonly TestApp _app = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    [Fact] // CLEAN-02
    public async Task Says_how_many_shows_could_not_be_checked()
    {
        var http = _app.Api();
        _app.Arr.Respond = (path, _) => path.StartsWith("episode?seriesId=1", StringComparison.Ordinal) ? throw new HttpRequestException(HttpRequestError.ConnectionError)
            : Task.FromResult(Json(path.Split('?')[0] switch
            {
                "series" => """[{"id": 1, "title": "Broken", "statistics": {"episodeFileCount": 1}}, {"id": 2, "title": "Fine", "statistics": {"episodeFileCount": 1}}]""",
                "episode" => """[{"id": 20, "seriesId": 2, "hasFile": true}]""",
                _ => "[]",
            }));
        using var made = await http.PostAsync("/api/apps/sonarr/instances", JsonContent.Create(new { name = "shows", api_url = "http://shows:1", api_key = "0123456789abcdef0123456789abcdef" }));
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var show in new[] { 1, 2 }) db.WatchProgress.Add(new() { UserId = 1, InstanceId = id, SeriesId = show, ItemId = show * 10, Watched = true, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var found = JsonNode.Parse(await http.GetStringAsync("/api/cleanup"))!;
        Assert.Equal(("Fine", "watched"), ((string)Assert.Single(found["titles"]!.AsArray())!["title"]!, (string)found["titles"]![0]!["reason"]!));
        Assert.Equal(1, (int)found["unchecked"]!);
    }

    [Fact]
    public async Task Leaves_out_favourites_and_every_My_List_and_remembers_what_to_keep()
    {
        var http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
            {
                "movie" => Json("""
                    [{"id": 1, "title": "Dune", "hasFile": true, "sizeOnDisk": 7}, {"id": 2, "title": "Loved", "hasFile": true},
                     {"id": 3, "title": "Listed", "hasFile": true}, {"id": 4, "title": "Old", "hasFile": true}]
                    """),
                "qualityprofile" => Json("[]"),
                _ => Json("{}"),
            });
        using var made = await http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { name = "movies", api_url = "http://movies:1", api_key = "0123456789abcdef0123456789abcdef" }));
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        async Task Change(Func<HuntarrDb, Task> change)
        {
            using var scope = _app.Services.CreateScope();
            await change(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
        }
        await Change(async db =>
        {
            db.FavoriteMovies.Add(new() { InstanceId = id, MovieId = 2 });
            db.MediaList.Add(new() { UserId = 99, InstanceId = id, ItemId = 3 }); // someone else's
            db.WatchProgress.Add(new() { UserId = 99, InstanceId = id, ItemId = 1, Watched = true, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        });
        async Task<string> Titles() => string.Join(", ", JsonNode.Parse(await http.GetStringAsync("/api/cleanup"))!["titles"]!.AsArray()
            .Select(t => $"{t!["title"]} {t["reason"]}{((bool)t["kept"]! ? " kept" : "")}"));
        Assert.Equal("Dune watched, Old unplayed", await Titles());

        var keep = $"/api/cleanup/{id}/4/keep";
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsync(keep, null)).StatusCode);
        Assert.Equal("Dune watched, Old unplayed kept", await Titles());
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(keep)).StatusCode);
        Assert.Equal("Dune watched, Old unplayed", await Titles());
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync($"/api/cleanup/{Guid.NewGuid()}/4/keep", null)).StatusCode);

        await http.PutAsync(keep, null);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/instances/{id}/movies/4")).StatusCode);
        await Change(async db => Assert.False(await db.CleanupKeeps.AnyAsync()));
        Assert.StartsWith("movie/4?deleteFiles=true", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url["http://movies:1/api/v3/".Length..]);
    }

    [Fact] // CLEAN-11
    public async Task Who_is_partway_through_or_follows_it_hears_once_that_it_leaves()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        await using var app = new TestApp(clock: clock);
        var http = app.Api();
        app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "series/1" => Json("""{"id": 1, "title": "Firefly", "certification": "TV-MA"}"""),
            "episode" => Json("""[{"id": 10, "seriesId": 1, "hasFile": true, "episodeFileId": 1}, {"id": 11, "seriesId": 1, "hasFile": true, "episodeFileId": 2}, {"id": 12, "seriesId": 1}]"""),
            ['/', ..] => Status(HttpStatusCode.Created), // the browsers' services
            _ => Json("[]"),
        });
        using var made = await http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "tv", api_url = "http://tv:1", api_key = "0123456789abcdef0123456789abcdef" });
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        var before = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "partway", "finished", "follows", "young", "neither" })
            {
                var user = new User { Username = name, Role = UserRole.User, MaxAge = name == "young" ? 10 : null, CreatedAt = before };
                db.Users.Add(user);
                await db.SaveChangesAsync();
                db.PushSubscriptions.Add(new() { UserId = user.Id, Endpoint = $"https://fcm.googleapis.com/{name}", EndpointHash = name, Auth = "BTBZMqHH6r4Tts7J_aSIgg",
                    P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" });
                if (name is "follows" or "young") db.FollowedShows.Add(new() { UserId = user.Id, InstanceId = id, SeriesId = 1, CreatedAt = before });
                if (name is "partway" or "finished") db.WatchProgress.Add(new() { UserId = user.Id, InstanceId = id, SeriesId = 1, ItemId = 10, Watched = true, UpdatedAt = before });
                if (name is "finished") db.WatchProgress.Add(new() { UserId = user.Id, InstanceId = id, SeriesId = 1, ItemId = 11, Watched = true, UpdatedAt = before });
            }
            await db.SaveChangesAsync();
        }
        (await http.PutAsJsonAsync($"/api/cleanup/{id}/1/leaving", new { days = 5 })).EnsureSuccessStatusCode();
        var job = app.Services.GetRequiredService<LeavingTitles>();
        await job.StopAsync(default);
        async Task<List<string>> Told()
        {
            await job.Pass(default);
            List<string> Now() => [.. app.Arr.Requests.Where(r => r.Url.StartsWith("https://fcm", StringComparison.Ordinal)).Select(r => r.Url.Split('/')[^1]).Order()];
            for (var i = 0; i < 20 && Now().Count < 2; i++) await Task.Delay(25);
            return Now();
        }
        Assert.Empty(await Told());
        clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(["follows", "partway"], await Told());
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(["follows", "partway"], await Told());
    }

    [Fact] // CLEAN-08..10
    public async Task A_title_with_a_day_is_deleted_on_it_unless_somebody_wants_it()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new TestApp(clock: clock);
        var http = app.Api();
        var renamed = false;
        string Movie(int id) => $$"""{"id": {{id}}, "title": "{{(renamed && id == 6 ? "Another" : $"T{id}")}}", "hasFile": true}""";
        app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json($"[{string.Join(",", Enumerable.Range(1, 7).Select(Movie))}]"),
            ['m', 'o', 'v', 'i', 'e', '/', var n] => Json(Movie(n - '0')),
            _ => Json("[]"),
        });
        using var made = await http.PostAsJsonAsync("/api/apps/radarr/instances", new { name = "movies", api_url = "http://movies:1", api_key = "0123456789abcdef0123456789abcdef" });
        var id = JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        async Task Change(Action<HuntarrDb> change)
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            change(db);
            await db.SaveChangesAsync();
        }
        async Task<HttpStatusCode> Leave(int item, int days) => (await http.PutAsJsonAsync($"/api/cleanup/{id}/{item}/leaving", new { days })).StatusCode;
        async Task<List<string>> Home() => [.. JsonNode.Parse(await http.GetStringAsync("/api/media/home"))!["leaving"]!.AsArray().Select(c => (string)c!["title"]!)];
        List<string> Deleted() => [.. app.Arr.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Url.Split('?')[0].Split('/')[^1])];
        var job = app.Services.GetRequiredService<LeavingTitles>();
        await job.StopAsync(default); // only the test looks

        await Change(db => db.MediaList.Add(new() { UserId = 99, InstanceId = id, ItemId = 7 }));
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.Conflict), (await Leave(1, 0), await Leave(7, 7))); // 7: on a My List
        Assert.Equal(HttpStatusCode.NoContent, await Leave(1, 14));
        for (var n = 2; n <= 6; n++) Assert.Equal(HttpStatusCode.NoContent, await Leave(n, 7));
        Assert.Equal(6, (await Home()).Count);
        await Change(db => db.NamedListItems.Add(new() { ListId = 1, InstanceId = id, ItemId = 6 })); // MEDIA-47: on a list with a name it stays too
        Assert.Equal(5, (await Home()).Count);
        await Change(db => db.NamedListItems.RemoveRange(db.NamedListItems));
        Assert.Equal("T1", (await Home())[^1]); // the first to go first

        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync($"/api/media/{id}/leaving/2/keep", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync($"/api/media/{id}/leaving/7/keep", null)).StatusCode); // it isn't leaving
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/cleanup/{id}/4/leaving")).StatusCode); // the admin thought again
        clock.Advance(TimeSpan.FromDays(1));
        await Change(db => db.WatchProgress.Add(new() { UserId = 99, InstanceId = id, ItemId = 3, UpdatedAt = clock.GetUtcNow().UtcDateTime }));
        var titles = JsonNode.Parse(await http.GetStringAsync("/api/cleanup"))!["titles"]!.AsArray();
        Assert.Equal(["T1", "T5", "T6"], titles.Where(t => t!["leaves_on"] is not null).Select(t => (string)t!["title"]!).Order());
        Assert.Equal(("T2", "tester"), titles.Where(t => t!["kept_by"] is not null).Select(t => ((string)t!["title"]!, (string)t["kept_by"]!)).Single());
        Assert.Equal((0, 0), (await job.Pass(default), Deleted().Count)); // nobody's day yet

        clock.Advance(TimeSpan.FromDays(6));
        renamed = true;
        Assert.Equal(1, await job.Pass(default));
        Assert.Equal(["5"], Deleted()); // 6 is another movie now, 3 was played, 2 kept, 1 still has a week
        await Change(db => Assert.Equal([1], db.LeavingTitles.Select(l => l.ItemId)));
    }
}
