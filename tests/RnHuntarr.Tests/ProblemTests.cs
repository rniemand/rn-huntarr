using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>PROB: a user reports what is wrong with an episode or movie, an admin solves it. REQ-13: admins get a message on their devices.</summary>
public sealed class ProblemTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _admin = null!, _anna = null!, _ben = null!;
    private Guid _sonarr;
    private int _file = 7;

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "episode/10" => Json($$"""{"id": 10, "seriesId": 1, "seasonNumber": 2, "episodeNumber": 3, "title": "Out of Gas", "hasFile": {{(_file > 0 ? "true" : "false")}}, "episodeFileId": {{_file}} }"""),
            "episode?episodeFileId=7" => Json("""[{"id": 10}, {"id": 11}]"""),
            "history/series?seriesId=1&seasonNumber=2" => Json("""
                [{"id": 1, "episodeId": 10, "eventType": "grabbed", "date": "2026-01-01T00:00:00Z", "downloadId": "OLD"}, {"id": 2, "episodeId": 10, "eventType": "grabbed", "date": "2026-02-01T00:00:00Z", "downloadId": "NEW"},
                {"id": 3, "episodeId": 10, "eventType": "downloadFolderImported", "date": "2026-02-01T01:00:00Z", "downloadId": "new"}, {"id": 4, "episodeId": 10, "eventType": "grabbed", "date": "2026-03-01T00:00:00Z", "downloadId": "FAILED"},
                {"id": 5, "episodeId": 11, "eventType": "grabbed", "date": "2026-02-01T00:00:00Z", "downloadId": "NEW"}]
                """),
            "episodefile/7" or "history/failed/2" => Status(HttpStatusCode.OK),
            "track/91" => Json("""{"id": 91, "title": "Roads", "albumId": 51}"""),
            "album/51" or "album/91" => Json("""{"id": 51, "title": "Dummy", "artist": {"id": 5, "artistName": "Portishead"}}"""),
            "command" => Json("""{"id": 5}"""),
            "series/1" => Json("""{"id": 1, "title": "Firefly"}"""),
            "series" => Json("""[{"id": 1, "title": "Firefly", "certification": "TV-MA"}]"""),
            ['/', ..] => Status(HttpStatusCode.Created), // the browsers' services
            _ => Status(HttpStatusCode.NotFound),
        });
        _admin = _app.Api();
        using (var res = await _admin.PostAsJsonAsync("/api/apps/sonarr/instances", new { api_url = "http://sonarr:1", api_key = "0123456789abcdef0123456789abcdef" }))
            _sonarr = (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "ben" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            foreach (var u in db.Users.ToList())
                db.PushSubscriptions.Add(new() { UserId = u.Id, Endpoint = $"https://fcm.googleapis.com/{u.Username}", EndpointHash = u.Username, Auth = "BTBZMqHH6r4Tts7J_aSIgg",
                    P256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4" });
            await db.SaveChangesAsync();
        }
        (_anna, _ben) = (await SignIn("anna"), await SignIn("ben"));
    }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<HttpClient> SignIn(string username)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
        return client;
    }
    private static async Task<HttpStatusCode> Post(HttpClient who, string url, object? body = null)
    {
        using var res = await who.PostAsJsonAsync(url, body ?? new { });
        return res.StatusCode;
    }
    private static async Task<List<JsonNode>> List(HttpClient who) => [.. (await who.GetFromJsonAsync<JsonArray>("/api/media/problems"))!.Select(r => r!)];
    /// <summary>The devices sent to, once there are that many.</summary>
    private async Task<List<string>> Pushed(int count)
    {
        List<string> Now() => [.. _app.Arr.Requests.Select(r => r.Url).Where(u => u.StartsWith("https://fcm", StringComparison.Ordinal)).Select(u => u.Split('/')[^1])];
        for (var i = 0; i < 200 && Now().Count < count; i++) await Task.Delay(25);
        await Task.Delay(50);
        return Now();
    }

    [Fact] // PROB-09
    public async Task A_song_or_an_album_is_reported_too()
    {
        using var res = await _admin.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        var lidarr = (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        var url = $"/api/media/{lidarr}/problems/91";
        Assert.Equal(HttpStatusCode.BadRequest, await Post(_anna, url, new { kind = "subtitles" }));
        Assert.Equal(HttpStatusCode.NotFound, await Post(_anna, $"/api/media/{_sonarr}/problems/10?album=true", new { kind = "sound" }));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_anna, url, new { kind = "wrong" }));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_anna, $"{url}?album=true", new { kind = "wrong" })); // an album with the song's number is another thing
        var all = await List(_admin);
        Assert.Equal(["music 91 5 Dummy by Portishead ", "music 51 5 Dummy by Portishead Roads"], all.Select(p => $"{p["type"]} {p["media_id"]} {p["season"]} {p["title"]} {p["episode"]}"));
        Assert.Equal(HttpStatusCode.NotFound, await Post(_admin, $"/api/media/problems/{all[1]["id"]}/replace"));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, $"/api/media/problems/{all[1]["id"]}/solve", new { answer = "Fixed" }));
        Assert.Equal([true, false], (await List(_anna)).Select(p => p["solved_at"] is null)); // only the song
    }

    [Fact]
    public async Task A_report_reaches_the_admin_and_solving_it_answers_everyone_with_the_same()
    {
        var url = $"/api/media/{_sonarr}/problems/10";
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await Post(_anna, url, new { kind = "x" }), await Post(_anna, url, new { kind = "other" }))); // other needs words
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Conflict), (await Post(_anna, url, new { kind = "sound", note = " Crackles " }), await Post(_anna, url, new { kind = "sound" })));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await Post(_ben, url, new { kind = "sound" }), await Post(_ben, url, new { kind = "subtitles" })));
        Assert.Equal(["tester", "tester", "tester"], await Pushed(3));

        var one = Assert.Single(await List(_anna));
        Assert.Equal(("Firefly", "S02E03 · Out of Gas", "Crackles", 2, 1, true), ((string)one["title"]!, (string)one["episode"]!, (string)one["note"]!, (int)one["season"]!, (int)one["media_id"]!, (bool)one["mine"]!));
        Assert.Equal(3, (await List(_admin)).Count);
        var solve = $"/api/media/problems/{one["id"]}/solve";
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.NoContent), (await Post(_ben, solve), await Post(_admin, solve, new { answer = "A better file" })));
        Assert.Equal(["anna", "ben"], (await Pushed(5))[3..].Order());

        Assert.Equal([("sound", "A better file", false), ("subtitles", null, false)], (await List(_ben)).OrderBy(p => (string)p["kind"]!).Select(p => ((string)p["kind"]!, (string?)p["answer"], (bool)p["seen"]!)));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_ben, "/api/media/problems/seen"));
        Assert.Equal(1, (await List(_ben)).Count(p => (bool)p["seen"]!)); // the open one isn't
        Assert.Equal(HttpStatusCode.NotFound, (await _ben.DeleteAsync($"/api/media/problems/{one["id"]}")).StatusCode); // anna's
        Assert.Equal(HttpStatusCode.NoContent, (await _anna.DeleteAsync($"/api/media/problems/{one["id"]}")).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent), (await Post(_ben, $"/api/media/problems/{one["id"]}/restore"), await Post(_anna, $"/api/media/problems/{one["id"]}/restore"))); // PROB-06
        Assert.Equal("A better file", (string?)Assert.Single(await List(_anna))["answer"]);
        Assert.Equal(HttpStatusCode.NoContent, await Post(_anna, url, new { kind = "sound" })); // it came back
        var again = (await List(_anna)).Single(p => p["solved_at"] is null)["id"];
        await _anna.DeleteAsync($"/api/media/problems/{again}");
        await Post(_anna, url, new { kind = "sound" });
        Assert.Equal(HttpStatusCode.Conflict, await Post(_anna, $"/api/media/problems/{again}/restore")); // reported again meanwhile
    }

    [Fact] // PROB-08
    public async Task An_admin_and_whoever_reported_it_write_to_each_other()
    {
        await Post(_anna, $"/api/media/{_sonarr}/problems/10", new { kind = "subtitles" });
        var id = (await List(_anna)).Single()["id"];
        var url = $"/api/media/problems/{id}/messages";
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await Post(_ben, url, new { text = "Me too" }), await Post(_admin, url, new { text = "  " }), await Post(_admin, url, new { text = new string('x', 501) })));
        Assert.Equal(HttpStatusCode.NoContent, await Post(_admin, url, new { text = " Which language? " }));
        Assert.Equal(["tester", "anna"], await Pushed(2));
        static async Task<(string Said, bool New)> Read(HttpClient who) => (await List(who)).Select(p => (string.Join(" / ", p["messages"]!.AsArray().Select(m => $"{((bool)m!["mine"]! ? "me" : m["username"])}: {m["text"]}")), (bool)p["new"]!)).Single();
        Assert.Equal((("tester: Which language?", true), ("me: Which language?", false)), (await Read(_anna), await Read(_admin)));
        await Post(_anna, "/api/media/problems/seen");
        Assert.Equal(HttpStatusCode.NoContent, await Post(_anna, url, new { text = "Dutch" }));
        Assert.Equal(["tester", "anna", "tester"], await Pushed(3));
        Assert.Equal((("tester: Which language? / me: Dutch", false), ("me: Which language? / anna: Dutch", true)), (await Read(_anna), await Read(_admin)));
        await Post(_admin, "/api/media/problems/seen");
        Assert.False((await Read(_admin)).New);

        await _anna.DeleteAsync($"/api/media/problems/{id}");
        using (var scope = _app.Services.CreateScope()) Assert.Empty(scope.ServiceProvider.GetRequiredService<HuntarrDb>().ProblemMessages);
        await Post(_anna, $"/api/media/problems/{id}/restore");
        Assert.Equal("tester: Which language? / me: Dutch", (await Read(_anna)).Said);
        await Post(_admin, $"/api/media/problems/{id}/solve");
        Assert.Equal(HttpStatusCode.Conflict, await Post(_anna, url, new { text = "Thanks" }));

        int anna; // her account goes, and what was said about her report with it
        using (var scope = _app.Services.CreateScope()) anna = scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users.Single(u => u.Username == "anna").Id;
        (await _admin.DeleteAsync($"/api/users/{anna}")).EnsureSuccessStatusCode();
        using (var scope = _app.Services.CreateScope()) Assert.Empty(scope.ServiceProvider.GetRequiredService<HuntarrDb>().ProblemMessages);
    }

    [Fact] // PROB-05
    public async Task Another_release_replaces_the_file_and_the_report_closes_once_it_is_there()
    {
        var url = $"/api/media/{_sonarr}/problems/10";
        await Post(_anna, url, new { kind = "sound" });
        await Post(_ben, url, new { kind = "broken" });
        var id = (await List(_anna)).Single()["id"];
        Assert.Equal(HttpStatusCode.Forbidden, await Post(_anna, $"/api/media/problems/{id}/replace"));
        using (var res = await _admin.PostAsJsonAsync($"/api/media/problems/{id}/replace", new { }))
            Assert.True((bool)(await res.Content.ReadFromJsonAsync<JsonNode>())!["blocked"]!);
        var made = _app.Arr.Requests.Where(r => r.Method != HttpMethod.Get && r.Url.StartsWith("http://sonarr")).ToList();
        Assert.Equal(["/episodefile/7", "/history/failed/2", "/command"], made.Select(r => r.Url[(r.Url.IndexOf("/v3", StringComparison.Ordinal) + 3)..])); // the file goes before anything is searched for
        Assert.Contains("[10,11]", made[2].Body); // both episodes of the file

        _file = 0;
        var notices = _app.Services.GetRequiredService<Notify.MediaNotices>();
        await notices.Check(default);
        Assert.Equal((2, true), ((await List(_admin)).Count(p => p["solved_at"] is null), (bool)(await List(_ben)).Single()["replacing"]!));

        _file = 8;
        await new Notify.MediaNotices(_app.Services.GetRequiredService<IServiceScopeFactory>(), _app.Services.GetRequiredService<Arr.ArrClientFactory>(), _app.Services.GetRequiredService<Notify.NotifyRules>(),
            _app.Services.GetRequiredService<Notify.WebPush>(), _app.Services.GetRequiredService<TitleAges>(), TimeProvider.System, _app.Services.GetRequiredService<BackgroundJobs>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Notify.MediaNotices>.Instance).Check(default); // after a restart
        Assert.All(await List(_admin), p => Assert.Equal("It was replaced with another release.", (string?)p["answer"]));
        Assert.Equal(["anna", "ben", "tester", "tester"], (await Pushed(4)).Order()); // two reports went to the admin; they come in any order
    }

    [Fact]
    public async Task An_age_limit_stops_reports_and_follows_of_what_it_hides()
    {
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Users.Single(u => u.Username == "ben").MaxAge = 10;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.NotFound, await Post(_ben, $"/api/media/{_sonarr}/problems/10", new { kind = "sound" }));
        Assert.Equal(HttpStatusCode.NotFound, (await _ben.PutAsync($"/api/media/{_sonarr}/follow/1", null)).StatusCode);
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await _anna.PutAsync($"/api/media/{_sonarr}/follow/1", null)).StatusCode);
        Assert.True((bool)(await _anna.GetFromJsonAsync<JsonNode>($"/api/media/{_sonarr}/follow/1"))!["following"]!);
        static async Task<string> Follows(HttpClient who) => string.Join(", ", (await who.GetFromJsonAsync<JsonNode>("/api/media/following"))!["shows"]!.AsArray().Select(s => $"{s!["id"]}"));
        Assert.Equal(("1", ""), (await Follows(_anna), await Follows(_ben))); // NOTIFY-18: each their own
        await _anna.DeleteAsync($"/api/media/{_sonarr}/follow/1");
        Assert.Equal("", await Follows(_anna));
    }
}
