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

    public HouseholdTests() => _app = new(clock: _clock);

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json(Movies),
            "series" => Json("""[{"id": 7, "title": "Bluey", "certification": "TV-Y", "statistics": {"episodeFileCount": 2}}]"""),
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
        await Send(_kid, "DELETE", "/api/messages");
        Assert.Empty((await Send(_kid, "GET", "/api/messages")).Body!.AsArray());

        // a kind that is muted on devices is still on the list
        await _kid.PutAsJsonAsync("/api/push/choices", new { muted = new[] { "follows" } });
        _app.Services.GetRequiredService<WebPush>().Send(PushKinds.Follows, kid, "Bluey", "A new episode", "/media");
        for (var n = 0; (await Send(_kid, "GET", "/api/messages")).Body!.AsArray().Count == 0; n++) { Assert.True(n < 400, "It took too long."); await Task.Delay(10); }
    }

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
        Assert.Equal([2, 1], more["played"]!.AsArray().Select(t => (int)t!["track_id"]!));
        Assert.Equal("Bach", (string)Assert.Single(more["similar"]!.AsArray())!["name"]!);
        Assert.Equal("Portishead", (string)Assert.Single((await Send(_anna, "GET", $"/api/media/{lidarr}/artists/2/more")).Body!["similar"]!.AsArray(), a => (int)a!["id"]! == 1)!["name"]!);
    }
}
