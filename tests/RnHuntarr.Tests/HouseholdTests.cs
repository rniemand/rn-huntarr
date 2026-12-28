using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Notify;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>What people who share a RnHuntarr do together: messages (NOTIFY-23), recommendations (MEDIA-67), playing a list (MEDIA-68), screen time (USERS-38), switching accounts (AUTH-11) and mixes (MEDIA-69, 70).</summary>
public sealed class HouseholdTests : IAsyncLifetime
{
    private const string Movies = """
        [{"id": 1, "title": "Alien", "year": 1979, "certification": "R", "hasFile": true}, {"id": 2, "title": "Up", "year": 2009, "certification": "PG", "hasFile": true},
         {"id": 3, "title": "Coco", "year": 2017, "certification": "PG", "hasFile": true}, {"id": 4, "title": "Not here", "certification": "PG"}]
        """;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 18, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _radarr, _sonarr;

    public HouseholdTests() => _app = new(s => s.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, TestSocket>(), _clock);

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json(Movies),
            "series" => Json("""[{"id": 7, "title": "Bluey", "certification": "TV-Y", "statistics": {"episodeFileCount": 2}}]"""),
            "episode/71" => Json("""{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1}"""),
            "artist" => Json("""[{"id": 5, "artistName": "ABBA"}]"""),
            "album" => Json("""[{"id": 51, "artistId": 5, "title": "Arrival"}]"""),
            "calendar" when path.Contains("includeSeries") => Json("""[{"id": 73, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "airDateUtc": "2026-12-20T08:00:00Z", "monitored": true, "series": {"title": "Bluey"}}]"""),
            "calendar" when path.Contains("includeArtist") => Json("[]"),
            "calendar" => Json("""[{"id": 1, "title": "Alien", "year": 1979, "monitored": true, "digitalRelease": "2026-12-21T00:00:00Z"}, {"id": 2, "title": "Up", "year": 2009, "monitored": true, "digitalRelease": "2026-12-22T00:00:00Z"}]"""),
            "episode" => Json("""[{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1}, {"id": 72, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 2}, {"id": 70, "seriesId": 7, "seasonNumber": 0, "episodeNumber": 1, "hasFile": true, "episodeFileId": 3}]"""),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        (_radarr, _sonarr) = (await Create("radarr"), await Create("sonarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = _clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        (_anna, _kid) = (await SignIn("anna"), await SignIn("kid"));
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<Guid> Create(string app)
    {
        using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
        return (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
    }

    private async Task<HttpClient> SignIn(string username)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpClient who, string method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(new(method), url) { Content = method == "GET" ? null : JsonContent.Create(body ?? new { }) };
        using var res = await who.SendAsync(request);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private async Task<int> IdOf(string name) => (int)(await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (string?)u!["username"] == name)!["id"]!;

    [Fact]
    public async Task What_is_recommended_arrives_as_a_message_but_not_over_an_age_limit()
    {
        var (anna, kid) = (await IdOf("anna"), await IdOf("kid"));
        static string Names(JsonNode? list) => string.Join(",", list!.AsArray().Select(a => (string)a!["username"]!));
        Assert.Equal(("tester", "kid,tester"), (Names((await Send(_anna, "GET", $"/api/media/{_radarr}/recommend/1")).Body), Names((await Send(_anna, "GET", $"/api/media/{_radarr}/recommend/2")).Body)));
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_kid, "POST", $"/api/media/{_radarr}/recommend/1", new { users = new[] { anna } })).Status); // he can't see it himself
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", $"/api/media/{_radarr}/recommend/1", new { users = new[] { kid, anna } })).Status);

        var url = $"/api/media/{_radarr}/recommend/2";
        Assert.Equal(1, (int)(await Send(_anna, "POST", url, new { users = new[] { kid }, note = " You will like the dog " })).Body!["told"]!);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "POST", url, new { users = new[] { kid } })).Status); // he hasn't read it yet
        Assert.Equal(1, (int)(await Send(_kid, "GET", "/api/messages/count")).Body!["unread"]!);
        var message = Assert.Single((await Send(_kid, "GET", "/api/messages")).Body!.AsArray())!;
        Assert.Equal(("anna recommends Up (2009)", "“You will like the dog”", $"/media/movie/{_radarr}/2", "recommended", false), ((string)message["title"]!, (string)message["body"]!, (string)message["url"]!, (string)message["kind"]!, (bool)message["read"]!));

        await Send(_anna, "POST", "/api/messages/read", new { id = (long)message["id"]! }); // not hers
        await Send(_kid, "POST", "/api/messages/read", new { url = "/media/requests" }); // NOTIFY-24: about another page
        await Send(_anna, "DELETE", $"/api/messages/{message["id"]}");
        Assert.Equal(1, (int)(await Send(_kid, "GET", "/api/messages/count")).Body!["unread"]!);
        await Send(_kid, "POST", "/api/messages/read", new { url = (string)message["url"]! });
        Assert.Equal(0, (int)(await Send(_kid, "GET", "/api/messages/count")).Body!["unread"]!);
        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", url, new { users = new[] { kid } })).Status);
        var undo = (long)(await Send(_kid, "DELETE", "/api/messages")).Body!["undo"]!;
        Assert.Empty((await Send(_kid, "GET", "/api/messages")).Body!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "POST", $"/api/messages/{undo}/restore")).Status); // NOTIFY-25: not hers
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), ((await Send(_kid, "POST", $"/api/messages/{undo}/restore")).Status, (await Send(_kid, "POST", $"/api/messages/{undo}/restore")).Status));
        var back = (await Send(_kid, "GET", "/api/messages")).Body!.AsArray();
        Assert.Equal(new[] { false, true }, back.Select(m => (bool)m!["read"]!)); // as they were
        await Send(_kid, "POST", $"/api/messages/{(await Send(_kid, "DELETE", $"/api/messages/{back[1]!["id"]}")).Body!["undo"]}/restore");
        Assert.Equal(2, (await Send(_kid, "GET", "/api/messages")).Body!.AsArray().Count);
        await Send(_kid, "DELETE", "/api/messages");
        Assert.Null((await Send(_kid, "DELETE", "/api/messages")).Body!["undo"]);

        // a kind that is muted on devices is still on the list
        await _kid.PutAsJsonAsync("/api/push/choices", new { muted = new[] { "follows" } });
        _app.Services.GetRequiredService<WebPush>().Send(PushKinds.Follows, kid, "Bluey", "A new episode", "/media");
        for (var n = 0; (await Send(_kid, "GET", "/api/messages")).Body!.AsArray().Count == 0; n++) { Assert.True(n < 400, "It took too long."); await Task.Delay(10); }
    }

    private async Task<List<JsonNode?>> Messages(HttpClient who, int count)
    {
        for (var n = 0; ; n++)
        {
            var all = (await Send(who, "GET", "/api/messages")).Body!.AsArray();
            if (all.Count >= count) { Assert.Equal(count, all.Count); return [.. all]; }
            Assert.True(n < 400, "It took too long.");
            await Task.Delay(10);
        }
    }

    [Fact] // MEDIA-87
    public async Task Who_watched_it_too_hears_so_and_marks_it_themselves()
    {
        var (anna, kid) = (await IdOf("anna"), await IdOf("kid"));
        var (film, episode) = ($"/api/media/{_radarr}/watched-with", $"/api/media/{_sonarr}/watched-with/71");
        Assert.DoesNotContain((await Send(_anna, "GET", $"{film}/1")).Body!.AsArray(), a => (string?)a!["username"] == "kid"); // over his limit
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", $"{film}/1", new { users = new[] { kid } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_kid, "POST", $"{film}/1", new { users = new[] { anna } })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", $"{film}/2", new { users = new[] { kid } })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "POST", $"{film}/2", new { users = new[] { kid } })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", episode, new { users = new[] { kid } })).Status);
        var all = await Messages(_kid, 2);
        Assert.Equal([("anna watched Bluey S01E01 with you", $"/media/show/{_sonarr}/7/1?watched=71", false), ("anna watched Up (2009) with you", $"/media/movie/{_radarr}/2?watched=2", false)],
            all.Select(m => ((string)m!["title"]!, (string)m["url"]!, (bool)m["reply"]!)));
        Assert.Equal(0, (int)(await Send(_kid, "GET", "/api/media/history")).Body!["total"]!); // nothing is marked for him
    }

    [Fact] // MEDIA-88, 89
    public async Task Music_is_recommended_too_and_an_answer_goes_back_once()
    {
        var (anna, kid, lidarr) = (await IdOf("anna"), await IdOf("kid"), await Create("lidarr"));
        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", $"/api/media/{lidarr}/recommend/5", new { users = new[] { kid } })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(_anna, "POST", $"/api/media/{lidarr}/recommend/51?album=true", new { users = new[] { kid } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "POST", $"/api/media/{lidarr}/recommend/51", new { users = new[] { kid } })).Status); // no such artist
        var all = await Messages(_kid, 2);
        Assert.Equal([("anna recommends Arrival by ABBA", $"/media/music/{lidarr}/5/51"), ("anna recommends ABBA", $"/media/music/{lidarr}/5")], all.Select(m => ((string)m!["title"]!, (string)m["url"]!)));

        var about = $"/api/messages/recommended?url=/media/music/{lidarr}/5/51";
        var album = (long)(await Send(_kid, "GET", about)).Body!["id"]!;
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), ((await Send(_anna, "GET", about)).Status, (await Send(_anna, "POST", $"/api/messages/{album}/reply", new { what = "liked" })).Status)); // hers to nobody
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_kid, "POST", $"/api/messages/{album}/reply", new { what = "hated" })).Status);
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.Conflict), ((await Send(_kid, "POST", $"/api/messages/{album}/reply", new { what = "done" })).Status, (await Send(_kid, "POST", $"/api/messages/{album}/reply", new { what = "liked" })).Status));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_kid, "GET", about)).Status);
        var answer = Assert.Single(await Messages(_anna, 1))!;
        Assert.Equal(("kid listened to Arrival by ABBA", false), ((string)answer["title"]!, (bool)answer["reply"]!)); // an answer isn't answered
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "POST", $"/api/messages/{answer["id"]}/reply", new { what = "liked" })).Status);
    }

    [Fact] // NOTIFY-26
    public async Task Whose_list_it_is_hears_once_a_day_what_others_put_on_it()
    {
        var named = (int)(await Send(_kid, "POST", "/api/media/lists", new { name = "Film night", shared = true })).Body!["id"]!;
        foreach (var film in new[] { 1, 2, 3 }) await _anna.PutAsync($"/api/media/{_radarr}/lists/{named}/{film}", null);
        await _anna.PutAsync($"/api/media/{_radarr}/lists/{named}/3", null); // it is there
        await _kid.PutAsync($"/api/media/{_sonarr}/lists/{named}/7", null); // his own
        var songs = (int)(await Send(_kid, "POST", "/api/saved-queues", new { name = "Party", tracks = Array.Empty<object>() })).Body!["id"]!;
        await Send(_kid, "PUT", $"/api/saved-queues/{songs}", new { name = "Party", shared = true, tracks = Array.Empty<object>() });
        var track = new { instance_id = await Create("lidarr"), track_id = 8, artist_id = 5, album_id = 51, title = "Tiger", artist = "ABBA", album = "Arrival" };
        Assert.True((await Send(_anna, "POST", $"/api/saved-queues/{songs}/tracks", new[] { track })).Status is HttpStatusCode.OK or HttpStatusCode.NoContent);
        Assert.Empty((await Send(_kid, "GET", "/api/messages")).Body!.AsArray());

        _clock.Advance(TimeSpan.FromDays(1));
        var all = (await Messages(_kid, 2)).Select(m => ((string)m!["title"]!, (string)m["body"]!, (string)m["url"]!)).Order();
        Assert.Equal([("anna added 2 titles to Film night", "Up (2009), Coco (2017)", $"/media/list/{named}"), ("anna added Tiger to Party", "", $"/queues/{songs}")], all); // Alien is over his limit
        _clock.Advance(TimeSpan.FromDays(1));
        await Task.Delay(200);
        await Messages(_kid, 2); // told once
    }

    [Fact] // CAL-05
    public async Task Each_account_has_a_calendar_link_with_only_what_is_its_own()
    {
        async Task<string?> Link(HttpClient who, string method) => (string?)(await Send(who, method, "/api/media/calendar-link")).Body?["path"];
        using var guest = _app.Api(signIn: false);
        Assert.Null(await Link(_kid, "GET"));
        var (kid, anna) = ((await Link(_kid, "POST"))!, (await Link(_anna, "POST"))!);
        Assert.Equal((kid, false), (await Link(_kid, "GET"), kid == anna));
        async Task<string> Read(string link) => string.Join(",", (await guest.GetStringAsync(link)).Split("\r\n").Where(l => l.StartsWith("SUMMARY:")).Select(l => l[8..]));
        Assert.Equal("", await Read(kid)); // nothing is his yet
        foreach (var film in new[] { 1, 2 }) await _anna.PutAsync($"/api/media/{_radarr}/list/{film}", null);
        await Follow(_kid, _sonarr, 7);
        using (var scope = _app.Services.CreateScope()) // from before he had an age limit
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.MediaList.Add(new() { UserId = await IdOf("kid"), InstanceId = _radarr, ItemId = 1, CreatedAt = _clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        Assert.Equal(("Bluey S01E03", "Alien (1979),Up (2009)"), (await Read(kid), await Read(anna)));
        await Send(_kid, "DELETE", "/api/media/calendar-link");
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.OK), ((await guest.GetAsync(kid)).StatusCode, (await guest.GetAsync(anna)).StatusCode));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(_kid, "GET", "/api/calendar-link")).Status); // everything stays the admins'
    }

    private static async Task Follow(HttpClient who, Guid instance, int show) => (await who.PutAsync($"/api/media/{instance}/follow/{show}", null)).EnsureSuccessStatusCode();

    [Fact]
    public async Task A_list_plays_in_the_order_it_was_put_in()
    {
        foreach (var id in new[] { 1, 2, 3, 4 }) await _anna.PutAsync($"/api/media/{_radarr}/list/{id}", null);
        async Task<int?> Next(string query = "", int list = 0, HttpClient? who = null) => (int?)(await Send(who ?? _anna, "GET", $"/api/media/lists/{list}/next{query}")).Body?["item_id"];
        Assert.Equal((3, 2), (await Next(), await Next($"?instance_id={_radarr}&item_id=3"))); // the last added first; 4 isn't here
        object Item(Guid instance, int item) => new { instance_id = instance, item_id = item };
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", "/api/media/lists/0/order", new { items = new[] { Item(_radarr, 2), Item(_radarr, 1), Item(_radarr, 3) } })).Status);
        Assert.Equal((2, 1, 3, null), (await Next(), await Next($"?instance_id={_radarr}&item_id=2"), await Next($"?instance_id={_radarr}&item_id=1"), await Next($"?instance_id={_radarr}&item_id=3")));
        await _anna.PutAsync($"/api/media/{_sonarr}/list/7", null); // at the end of a list in an order; a show starts with its first episode, not a special
        Assert.Equal(71, await Next($"?instance_id={_radarr}&item_id=3"));
        await _anna.PutAsJsonAsync($"/api/media/{_radarr}/watched", new { movie_id = 2, watched = true });
        Assert.Equal(1, await Next());
        var places = (await _anna.GetFromJsonAsync<JsonNode>("/api/media/titles"))!["titles"]!.AsArray().ToDictionary(t => (string)t!["title"]!, t => (int)t!["place"]!);
        Assert.Equal((1, 2, 3, 4), (places["Up"], places["Alien"], places["Coco"], places["Not here"]));
        await Send(_anna, "PUT", "/api/media/lists/0/order", new { items = Array.Empty<object>() });
        Assert.Equal(71, await Next()); // the last added first again

        var named = (int)(await Send(_anna, "POST", "/api/media/lists", new { name = "Film night", shared = true })).Body!["id"]!;
        await _anna.PutAsync($"/api/media/{_radarr}/lists/{named}/1", null);
        await _anna.PutAsync($"/api/media/{_radarr}/lists/{named}/3", null);
        Assert.Equal(HttpStatusCode.NoContent, (await _kid.PutAsync($"/api/media/{_sonarr}/lists/{named}/7", null)).StatusCode); // a show is asked about as a show, not as an episode
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_kid, "PUT", $"/api/media/lists/{named}/order", new { items = new[] { Item(_radarr, 1), Item(_radarr, 3), Item(_sonarr, 7) } })).Status);
        Assert.Equal((1, 3), (await Next(list: named), await Next(list: named, who: _kid))); // Alien is over his limit
        Assert.True((bool)(await Send(_kid, "GET", "/api/media/lists")).Body![0]!["ordered"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "GET", "/api/media/lists/99/next")).Status);
    }

    [Theory]
    [InlineData(60, 0, null, null, 3600)]
    [InlineData(60, 3500, null, null, 100)]
    [InlineData(60, 3600, null, null, 0)]
    [InlineData(null, 9999, "20:00", "07:00", 7200)] // it is 18:00
    [InlineData(300, 0, "20:00", "07:00", 7200)]
    [InlineData(null, 0, "17:00", "07:00", 0)]
    [InlineData(null, 0, null, null, null)]
    public void Time_left_is_the_least_of_the_limit_and_bedtime(int? minutes, int watched, string? from, string? until, int? left)
    {
        var user = new User { DailyMinutes = minutes, BedStart = from is null ? null : TimeOnly.Parse(from), BedEnd = until is null ? null : TimeOnly.Parse(until) };
        var time = ScreenTime.Of(user, watched, new DateTime(2026, 12, 16, 18, 0, 0));
        Assert.Equal((left, left == 0), (time.SecondsLeft, time.Why is not null));
        user.Role = UserRole.Admin;
        Assert.Null(ScreenTime.Of(user, watched, new DateTime(2026, 12, 16, 18, 0, 0)).SecondsLeft);
    }

    [Theory] // USERS-42: 60 minutes and 20:00-07:00; at the weekend 120, and 22:30-09:00. 16 December 2026 is a Wednesday
    [InlineData("2026-12-16T18:00", 3600, null)]
    [InlineData("2026-12-17T21:00", 0, "07:00")]
    [InlineData("2026-12-18T21:00", 3600, null)] // Friday evening: still Friday's minutes
    [InlineData("2026-12-18T22:00", 1800, null)]
    [InlineData("2026-12-19T08:00", 0, "09:00")]
    [InlineData("2026-12-19T12:00", 7200, null)]
    [InlineData("2026-12-20T08:00", 0, "09:00")] // Saturday's night
    [InlineData("2026-12-20T19:00", 3600, null)] // Sunday's is a school night
    [InlineData("2026-12-20T20:00", 0, "07:00")]
    [InlineData("2026-12-21T08:00", 3600, null)]
    public void The_weekend_has_its_own_minutes_and_nights(string now, int left, string? again)
    {
        var user = new User { DailyMinutes = 60, BedStart = new(20, 0), BedEnd = new(7, 0), OwnWeekend = true, WeekendMinutes = 120, WeekendBedStart = new(22, 30), WeekendBedEnd = new(9, 0) };
        var time = ScreenTime.Of(user, 0, DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((left, again), (time.SecondsLeft, time.Why?.Split("from ")[1].TrimEnd('.')));
    }

    [Theory] // USERS-42: only the weekend is limited, with a bedtime after midnight
    [InlineData("2026-12-16T23:00", null)]
    [InlineData("2026-12-18T23:30", 3600)]
    [InlineData("2026-12-19T00:30", 0)]
    [InlineData("2026-12-20T00:45", 0)]
    [InlineData("2026-12-21T00:45", null)]
    public void A_bedtime_after_midnight_belongs_to_the_evening_before(string now, int? left) =>
        Assert.Equal(left, ScreenTime.Of(new User { OwnWeekend = true, WeekendBedStart = new(0, 30), WeekendBedEnd = new(8, 0) }, 0, DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture)).SecondsLeft);

    [Fact] // USERS-42, 43
    public async Task An_account_that_is_looked_after_has_a_weekend_and_a_history_the_admins_see()
    {
        var (anna, kid) = (await IdOf("anna"), await IdOf("kid"));
        async Task<JsonNode> Row() => (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (int)u!["id"]! == anna)!;
        async Task<(HttpStatusCode Status, JsonNode? Body)> Set(object body) => await Send(_admin, "PUT", $"/api/users/{anna}/screen-time", body);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_admin, "GET", $"/api/users/{anna}/history")).Status); // nobody looks after her
        Assert.False((bool)(await Send(_anna, "GET", "/api/media/history")).Body!["seen"]!);
        var wrong = await Set(new { daily_minutes = 60, weekend = new { bed_start = "22:00:00" } });
        Assert.Equal((HttpStatusCode.BadRequest, true), (wrong.Status, wrong.Body!["errors"]!["weekend.bed_end"] is not null));
        Assert.Equal(HttpStatusCode.NoContent, (await Set(new { daily_minutes = 60, weekend = new { daily_minutes = 60 } })).Status);
        Assert.Null((await Row())["weekend"]); // the same is no weekend of its own
        await Set(new { weekend = new { daily_minutes = 0 } });
        Assert.Equal(0, (int)(await Row())["weekend"]!["daily_minutes"]!);
        Assert.True((bool)(await Send(_anna, "GET", "/api/auth/mode")).Body!["screen_time"]!);
        Assert.Null((string?)(await Send(_anna, "GET", "/api/media/screen-time")).Body!["why"]); // it is Wednesday
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal("This account can't watch videos today.", (string)(await Send(_anna, "GET", "/api/media/screen-time")).Body!["why"]!);

        await _kid.PutAsJsonAsync($"/api/media/{_radarr}/watched", new { movie_id = 2, watched = true });
        await _anna.PutAsJsonAsync($"/api/media/{_radarr}/watched", new { movie_id = 3, watched = true });
        var seen = (await Send(_admin, "GET", $"/api/users/{kid}/history")).Body!;
        Assert.Equal(("kid", "Up", false), ((string)seen["username"]!, (string)Assert.Single(seen["items"]!.AsArray())!["title"]!, (bool)seen["seen"]!));
        Assert.True((bool)(await Send(_kid, "GET", "/api/media/history")).Body!["seen"]!); // and he knows
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.NotFound), ((await Send(_anna, "GET", $"/api/users/{kid}/history")).Status, (await Send(_admin, "GET", "/api/users/99/history")).Status));
    }

    [Fact] // AUTH-12
    public async Task A_tv_is_let_in_with_a_code_by_somebody_who_is_signed_in()
    {
        async Task<(string Code, string Key)> Start(HttpClient tv)
        {
            var made = (await Send(tv, "POST", "/api/auth/tv", new { origin = "https://home.example" })).Body!;
            Assert.StartsWith("data:image/png;base64,", (string)made["qr_code"]!);
            return ((string)made["code"]!, (string)made["key"]!);
        }
        async Task<HttpStatusCode> Enter(HttpClient tv, string key) => (await Send(tv, "POST", "/api/auth/tv/enter", new { key })).Status;
        async Task<string?> Who(HttpClient tv) => (string?)(await Send(tv, "GET", "/api/auth/mode")).Body!["username"];
        // each at an address of its own: the sign-in limit goes by it
        HttpClient From(string ip, HttpClient who) { who.DefaultRequestHeaders.Add(TestSocket.Header, ip); return who; }
        foreach (var (ip, who) in new[] { ("10.0.0.1", _anna), ("10.0.0.2", _kid), ("10.0.0.3", _admin) }) From(ip, who);
        var tv = From("10.0.0.4", _app.Api(signIn: false));
        var (code, key) = await Start(tv);
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized), (await Enter(tv, key), await Enter(tv, code), (await Send(tv, "GET", $"/api/user/tv/{code}")).Status));
        var typed = code.Replace("-", "").ToLowerInvariant();
        Assert.False((bool)(await Send(_kid, "GET", $"/api/user/tv/{typed}")).Body!["password"]!);
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), ((await Send(_kid, "POST", $"/api/user/tv/{typed}", new { })).Status, (await Send(_anna, "POST", $"/api/user/tv/{code}", new { })).Status)); // the first one counts
        Assert.Equal((HttpStatusCode.OK, "kid", HttpStatusCode.NotFound), (await Enter(tv, key), await Who(tv), await Enter(_app.Api(signIn: false), key))); // once

        var other = From("10.0.0.5", _app.Api(signIn: false));
        (code, key) = await Start(other);
        Assert.True((bool)(await Send(_admin, "GET", $"/api/user/tv/{code}")).Body!["password"]!);
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NoContent), ((await Send(_admin, "POST", $"/api/user/tv/{code}", new { password = "wrong" })).Status, await Enter(other, key)));
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, null), ((await Send(_admin, "POST", $"/api/user/tv/{code}", new { password = TestApp.Password })).Status, await Enter(other, key), await Who(other)));
    }

    [Fact] // REQ-30
    public async Task Who_waits_a_week_for_a_request_hears_once_how_it_is()
    {
        await _app.Stopped<MediaNotices>();
        var (kid, films) = (await IdOf("kid"), "[]");
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch { "movie" => Json(films), "queue" => Json("{\"records\": [], \"totalRecords\": 0}"), _ => Json("[]") });
        string Film(int id, string more) => $$"""{"id": {{id}}, "title": "Film {{id}}", "tmdbId": {{id}}, "certification": "PG", "status": "released", "digitalRelease": "2020-01-01T00:00:00Z" {{more}} }""";
        films = $"[{Film(1, ", \"monitored\": true")}, {Film(2, "")}, {Film(3, ", \"hasFile\": true")}, {Film(4, ", \"monitored\": true").Replace("2020-01-01", "2027-01-20").Replace("released", "announced")}]";
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var id in new[] { 1, 2, 3, 4 }) db.MediaRequests.Add(new() { UserId = kid, InstanceId = _radarr, App = ArrApp.Radarr, Key = id, Title = $"Film {id}", CreatedAt = _clock.GetUtcNow().UtcDateTime, Approved = true, WaitsSince = _clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        async Task<List<string>> Told(int most = 0)
        {
            await _app.Services.GetRequiredService<MediaNotices>().Check(CancellationToken.None);
            using var scope = _app.Services.CreateScope();
            var inbox = scope.ServiceProvider.GetRequiredService<HuntarrDb>().InboxMessages.AsNoTracking().Where(m => m.UserId == kid);
            for (var n = 0; n < 400 && await inbox.CountAsync() < most; n++) await Task.Delay(10); // messages are written behind it
            await Task.Delay(200); // and no more than those
            return [.. (await inbox.ToListAsync()).Select(m => $"{m.Title}: {m.Body}").Order()];
        }
        Assert.Empty(await Told());
        _clock.Advance(TimeSpan.FromDays(7.1));
        var told = await Told(2);
        Assert.True(told.Count == 2, string.Join(" | ", told));
        Assert.StartsWith("Film 1 isn't here yet: It is still being looked for", told[0]);
        Assert.StartsWith("Film 2 isn't here yet: Nothing looks for it any more", told[1]);
        _clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(2, (await Told()).Count); // once; and 4 isn't out yet
    }

    [Fact]
    public async Task Watching_uses_up_the_screen_time_and_clearing_the_history_does_not_bring_it_back()
    {
        var kid = await IdOf("kid");
        async Task<HttpStatusCode> Set(object body, HttpClient? who = null) => (await Send(who ?? _admin, "PUT", $"/api/users/{kid}/screen-time", body)).Status;
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (await Set(new { daily_minutes = 5 }, _kid), await Set(new { daily_minutes = -1 }), await Set(new { bed_start = "20:00:00" })));
        Assert.Equal(HttpStatusCode.NoContent, await Set(new { daily_minutes = 1 }));
        var place = $"/api/instances/{_radarr}/watch/2/progress";
        Assert.Equal(60, (int)(await Send(_kid, "PUT", place, new { position = 0, duration = 5000 })).Body!["seconds_left"]!);
        for (var at = 10; at <= 50; at += 10)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Equal(60 - at, (int)(await Send(_kid, "PUT", place, new { position = at, duration = 5000 })).Body!["seconds_left"]!);
        }
        await _kid.DeleteAsync("/api/media/history");
        Assert.Equal(10, (int)(await Send(_kid, "GET", "/api/media/screen-time")).Body!["seconds_left"]!);
        await Send(_kid, "PUT", place, new { position = 100, duration = 5000 });
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Contains("1 minute today", (string)(await Send(_kid, "PUT", place, new { position = 120, duration = 5000 })).Body!["why"]!);
        var refused = await Send(_kid, "POST", $"/api/instances/{_radarr}/watch/2");
        Assert.Equal((HttpStatusCode.Forbidden, true), (refused.Status, (bool)refused.Body!["screen_time"]!));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(_kid, "GET", $"/api/instances/{_sonarr}/series/7/seasons/1/download")).Status);
        Assert.True((bool)(await Send(_kid, "GET", "/api/auth/mode")).Body!["screen_time"]!);
        var row = (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (int)u!["id"]! == kid)!;
        Assert.Equal((1, 1), ((int)row["daily_minutes"]!, (int)row["watched_today"]!));

        _clock.Advance(TimeSpan.FromHours(24)); // tomorrow
        Assert.Equal(60, (int)(await Send(_kid, "GET", "/api/media/screen-time")).Body!["seconds_left"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", place, new { position = 0, duration = 5000 })).Status); // no limit, nothing to say
    }

    [Fact] // USERS-40
    public async Task Who_asks_for_more_screen_time_gets_it_for_that_day_also_past_bedtime()
    {
        var kid = await IdOf("kid");
        async Task<JsonNode> Time() => (await Send(_kid, "GET", "/api/media/screen-time")).Body!;
        async Task<HttpStatusCode> Give(int minutes, HttpClient? who = null) => (await Send(who ?? _admin, "POST", $"/api/users/{kid}/screen-time/more", new { minutes })).Status;
        async Task<JsonNode> Row() => (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (int)u!["id"]! == kid)!;
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (await Give(15), (await Send(_kid, "POST", "/api/media/screen-time/ask")).Status)); // no screen time

        await Send(_admin, "PUT", $"/api/users/{kid}/screen-time", new { daily_minutes = 0 });
        Assert.NotNull((string?)(await Time())["why"]);
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, (await Send(_kid, "POST", "/api/media/screen-time/ask")).Status);
        Assert.Equal((true, true), ((bool)(await Time())["asked"]!, (bool)(await Row())["asked_for_time"]!));
        for (var n = 0; (await _admin.GetFromJsonAsync<JsonArray>("/api/messages"))!.Count == 0; n++) { Assert.True(n < 400, "It took too long."); await Task.Delay(10); }
        Assert.Equal("kid asks for more screen time", (string)Assert.Single((await _admin.GetFromJsonAsync<JsonArray>("/api/messages"))!)!["title"]!);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.NoContent), (await Give(15, _kid), await Give(20), await Give(15)));
        var time = await Time();
        Assert.Equal((900, null, false), ((int)time["seconds_left"]!, (string?)time["why"], (bool)time["asked"]!));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_admin, "POST", $"/api/users/{kid}/screen-time/more", new { minutes = 15, asked = true })).Status); // USERS-41: somebody was first
        Assert.Equal((15, false), ((int)(await Row())["extra_today"]!, (bool)(await Row())["asked_for_time"]!));

        await Send(_admin, "PUT", $"/api/users/{kid}/screen-time", new { bed_start = "20:00:00", bed_end = "07:00:00" }); // it is 18:00
        _clock.Advance(TimeSpan.FromMinutes(5 * 60 + 50));
        Assert.Contains("bedtime", (string)(await Time())["why"]!);
        await Give(30);
        Assert.Equal(1800, (int)(await Time())["seconds_left"]!);
        _clock.Advance(TimeSpan.FromMinutes(20)); // 00:10, the next day
        Assert.Equal(600, (int)(await Time())["seconds_left"]!);
        _clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Contains("bedtime", (string)(await Time())["why"]!);
        await Send(_admin, "PUT", $"/api/users/{kid}/screen-time", new { daily_minutes = 0 });
        Assert.Equal(0, (int)(await Time())["seconds_left"]!); // yesterday's extra is gone
    }

    [Fact] // MEDIA-83
    public async Task Others_are_invited_to_a_room_but_not_to_what_they_may_not_see()
    {
        static List<string> Names(JsonNode? body) => [.. body!.AsArray().Select(o => (string)o!["username"]!)];
        var (anna, kid) = (await IdOf("anna"), await IdOf("kid"));
        var rooms = _app.Services.GetRequiredService<RnHuntarr.Watch.Together>();
        string Room(string app, Guid instance, int item, string name) => $"/api/media/invite/watch/{rooms.Start(new(app, instance, item, name), 0, false)!.Code}";

        var alien = Room("radarr", _radarr, 1, "Alien");
        Assert.Equal(["anna"], Names((await Send(_admin, "GET", alien)).Body)); // it is rated R
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), ((await Send(_kid, "GET", alien)).Status, (await Send(_admin, "GET", "/api/media/invite/watch/none")).Status));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_admin, "POST", alien, new { users = new[] { kid } })).Status);
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await Send(_admin, "POST", alien, new { users = new[] { anna, kid } })).Status);
        var told = Assert.Single((await _anna.GetFromJsonAsync<JsonArray>("/api/messages"))!)!; // once, though asked twice
        Assert.Equal(("tester invites you to watch Alien together", $"/watch/radarr/{_radarr}/1?together={alien.Split('/')[^1]}"), ((string)told["title"]!, (string)told["url"]!));
        Assert.Empty((await _kid.GetFromJsonAsync<JsonArray>("/api/messages"))!);

        Assert.Equal(["anna", "kid"], Names((await Send(_admin, "GET", Room("sonarr", _sonarr, 71, "Bluey S01E01"))).Body)); // by the show of the episode

        var pick = _app.Services.GetRequiredService<RnHuntarr.Media.Picks>().Start("movie", true, [new("movie", _radarr, 2, "Up", 2009, null, 90, 7, [])])!;
        pick.Join(null, "anna", new HashSet<(Guid, int)>());
        Assert.Equal(["kid"], Names((await Send(_admin, "GET", $"/api/media/invite/pick/{pick.Code}")).Body)); // anna is there
        await Send(_admin, "POST", $"/api/media/invite/pick/{pick.Code}", new { users = new[] { kid } });
        Assert.Equal("tester wants to pick a movie with you", (string)Assert.Single((await _kid.GetFromJsonAsync<JsonArray>("/api/messages"))!)!["title"]!);
    }

    [Fact] // MEDIA-84
    public async Task Pick_together_keeps_to_a_length_and_a_genre()
    {
        const string films = """
            [{"id": 1, "title": "A", "runtime": 80, "genres": ["Comedy"], "hasFile": true}, {"id": 2, "title": "B", "runtime": 89, "genres": ["Comedy", "Drama"], "hasFile": true},
             {"id": 3, "title": "C", "runtime": 90, "genres": ["Comedy"], "hasFile": true}, {"id": 4, "title": "D", "genres": ["Comedy"], "hasFile": true}, {"id": 5, "title": "E", "runtime": 70, "genres": ["Drama"], "hasFile": true}]
            """;
        _app.Arr.Respond = (path, _) => Task.FromResult(Json(path.Split('?')[0] == "movie" ? films : "[]"));
        async Task<string> Titles(object body)
        {
            var (status, state) = await Send(_anna, "POST", "/api/media/picks", body);
            if (status != HttpStatusCode.OK) return status.ToString();
            var joined = (await Send(_anna, "POST", $"/api/media/picks/{state!["code"]}/join")).Body!;
            return string.Concat(joined["titles"]!.AsArray().Select(t => (string)t!["title"]!).Order());
        }
        Assert.Equal("ABCDE", await Titles(new { kind = "movie" }));
        Assert.Equal("AB", await Titles(new { kind = "movie", under = 90, genre = "Comedy" }));
        Assert.Equal("BE", await Titles(new { kind = "movie", genre = "Drama" }));
        Assert.Equal("Conflict", await Titles(new { kind = "movie", under = 75 })); // one is nothing to choose from
    }

    [Fact] // MEDIA-82
    public async Task What_was_picked_together_starts_for_everybody_in_one_room()
    {
        foreach (var (kind, instance, item, title) in new[] { ("movie", _radarr, 2, "Up"), ("show", _sonarr, 7, "Bluey") })
        {
            var room = _app.Services.GetRequiredService<RnHuntarr.Media.Picks>().Start(kind, true, [new(kind, instance, item, title, 2009, null, 90, 7, []), new(kind, instance, 99, "Other", 2009, null, 90, 7, [])])!;
            var all = new HashSet<(Guid, int)> { (instance, item), (instance, 99) };
            var (anna, kid) = (room.Join(null, "anna", all)!.Member, room.Join(null, "kid", all)!.Member);
            var url = $"/api/media/picks/{room.Code}";
            async Task<(HttpStatusCode Status, JsonNode? Body)> Watch(HttpClient who, Guid member) => await Send(who, "POST", $"{url}/watch", new { member, instance_id = instance, id = item });
            Assert.Null((await Watch(_anna, anna)).Body!["watch"]); // nothing was agreed on yet
            foreach (var member in new[] { anna, kid }) room.Vote(member, instance, item, true);
            Assert.Equal(HttpStatusCode.NotFound, (await Watch(_anna, Guid.NewGuid())).Status);

            var link = (string)(await Watch(_anna, anna)).Body!["watch"]!;
            Assert.StartsWith($"/watch/{(kind == "movie" ? "radarr" : "sonarr")}/{instance}/{(kind == "movie" ? 2 : 71)}?together=", link);
            Assert.Equal((link, link), ((string)(await Watch(_kid, kid)).Body!["watch"]!, (string)(await Send(_kid, "GET", $"{url}?member={kid}")).Body!["watch"]!));
            Assert.Equal(kind == "movie" ? "Up" : "Bluey S01E01", _app.Services.GetRequiredService<RnHuntarr.Watch.Together>().Find(link.Split('=')[1])!.Now().Title);
            Assert.Null((await Send(_kid, "POST", $"{url}/again", new { member = kid, instance_id = instance, id = item })).Body!["watch"]);
        }
    }

    [Fact]
    public async Task Accounts_in_one_browser_are_switched_between_but_not_around_a_limit()
    {
        var (admin, anna, kid) = (User.FirstId, await IdOf("anna"), await IdOf("kid"));
        async Task<string> Who() => (string)(await Send(_anna, "GET", "/api/auth/mode")).Body!["username"]!;
        async Task<string> Others() => string.Join(",", (await Send(_anna, "GET", "/api/auth/accounts")).Body!.AsArray().Select(a => $"{a!["username"]}{((bool)a["password"]! ? "*" : "")}"));
        async Task<HttpStatusCode> Add(string username) => (await Send(_anna, "POST", "/api/auth/login?keep=true", new { username, password = TestApp.Password })).Status;
        async Task<HttpStatusCode> Switch(int to) => (await Send(_anna, "POST", "/api/auth/switch", new { user_id = to })).Status;

        Assert.Equal(("", HttpStatusCode.NotFound), (await Others(), await Switch(kid))); // signed in elsewhere, not here
        Assert.Equal((HttpStatusCode.OK, "tester", "anna"), (await Add("tester"), await Who(), await Others()));
        Assert.Equal((HttpStatusCode.OK, "anna", "tester*", HttpStatusCode.Forbidden, "anna"), (await Switch(anna), await Who(), await Others(), await Switch(admin), await Who()));
        Assert.Equal((HttpStatusCode.OK, "kid", "anna*,tester*"), (await Add("kid"), await Who(), await Others()));
        Assert.Equal((HttpStatusCode.Forbidden, "kid"), (await Switch(anna), await Who())); // his age limit would be gone

        await _anna.PostAsync("/api/auth/logout", null); // nobody is left signed in
        Assert.Equal("", await Others());
        using var scope = _app.Services.CreateScope();
        Assert.Equal(["kid", "tester"], (await scope.ServiceProvider.GetRequiredService<HuntarrDb>().UserSessions.AsNoTracking().Join(scope.ServiceProvider.GetRequiredService<HuntarrDb>().Users, s => s.UserId, u => u.Id, (s, u) => u.Username).ToListAsync()).Order());
    }

    [Fact]
    public async Task Mixes_and_an_artists_page_go_by_what_was_played()
    {
        var lidarr = await Create("lidarr");
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "artist" => Json("""
                [{"id": 1, "artistName": "Portishead", "foreignArtistId": "8f6bd1e4-fbe1-4f50-aa9b-94c450ec0f11", "genres": ["Trip Hop", "Electronic"], "statistics": {"trackFileCount": 9}},
                 {"id": 2, "artistName": "Tricky", "foreignArtistId": "b9545342-1e6d-4dae-84ac-013374ad8d7c", "genres": ["Trip Hop", "Electronic"], "statistics": {"trackFileCount": 9}},
                 {"id": 3, "artistName": "Bach", "foreignArtistId": "24f1766e-9635-4d58-a4d4-9413f9f98a4c", "genres": ["Classical"], "statistics": {"trackFileCount": 9}}]
                """),
            "track" => Json("[" + string.Join(",", path.Split("trackIds=").Skip(1).Select(p => int.Parse(p.TrimEnd('&'))).Select(id => $$"""{"id": {{id}}, "title": "Song {{id}}", "albumId": 1, "artistId": 1, "hasFile": true, "trackFileId": {{id}} }""")) + "]"),
            "album" => Json("""
                [{"id": 1, "artistId": 1, "title": "Dummy", "albumType": "Album", "monitored": true, "foreignAlbumId": "76df3287-6cda-33eb-8e9a-044b5e15ffdd", "statistics": {"trackFileCount": 9}},
                 {"id": 2, "artistId": 1, "title": "Third", "albumType": "Album", "monitored": false, "foreignAlbumId": "11111111-6cda-33eb-8e9a-044b5e15ffdd", "statistics": {"trackFileCount": 0}}]
                """),
            var p when p.Contains("similar-artists") => Json(path.Contains("b9545342") ? "[]" : """[{"artist_mbid": "24F1766E-9635-4D58-A4D4-9413F9F98A4C", "name": "Bach", "score": 9}]"""),
            _ => Json("[]"),
        });
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var (anna, now) = (db.Users.Single(u => u.Username == "anna").Id, _clock.GetUtcNow().UtcDateTime);
            for (var n = 1; n <= 24; n++)
            {
                db.Songs.Add(new() { InstanceId = lidarr, TrackId = n, ArtistId = n <= 20 ? 1 : 2, AlbumId = 1, Title = $"Song {n}", Artist = "Portishead", Album = "Dummy", Genres = "|Trip Hop|" });
                if (n <= 12) db.LikedTracks.Add(new() { UserId = anna, InstanceId = lidarr, TrackId = n, LikedAt = now });
                if (n <= 2) db.TrackPlays.Add(new() { UserId = anna, InstanceId = lidarr, TrackId = n, Count = n, LastPlayedAt = now.AddDays(n == 1 ? -1 : -90) });
            }
            db.TrackRatings.Add(new() { UserId = anna, InstanceId = lidarr, TrackId = 20, Rating = 4, RatedAt = now });
            await db.SaveChangesAsync();
        }
        var mixes = (await Send(_anna, "GET", "/api/media/mixes")).Body!.AsArray();
        Assert.Equal(["forgotten 12", "unheard 22", "genre:Trip Hop 24"], mixes.Select(m => $"{m!["key"]} {m["songs"]}")); // but the one she played yesterday, and with the one rated 4
        var songs = (await Send(_anna, "GET", "/api/media/mixes/forgotten")).Body!["tracks"]!.AsArray().Select(t => (int)t!["track_id"]!).ToHashSet();
        Assert.True(songs.Count == 12 && !songs.Contains(1) && songs.Contains(20));
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "GET", "/api/media/mixes/nonsense")).Status);
        Assert.Equal(["unheard 24"], (await Send(_kid, "GET", "/api/media/mixes")).Body!.AsArray().Select(m => $"{m!["key"]} {m["songs"]}"));

        var more = (await Send(_anna, "GET", $"/api/media/{lidarr}/artists/1/more")).Body!;
        Assert.Equal(("Third", false, false), Assert.Single(more["missing"]!.AsArray().Select(a => ((string)a!["title"]!, (bool)a["wanted"]!, (bool)a["asked"]!)))); // REQ-31
        Assert.Equal([2, 1], more["played"]!.AsArray().Select(t => (int)t!["track_id"]!));
        Assert.Equal("Bach", (string)Assert.Single(more["similar"]!.AsArray())!["name"]!);
        Assert.Equal("Portishead", (string)Assert.Single((await Send(_anna, "GET", $"/api/media/{lidarr}/artists/2/more")).Body!["similar"]!.AsArray(), a => (int)a!["id"]! == 1)!["name"]!);
    }
}
