using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Notify;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>Not for me (MEDIA-97), how much is left (MEDIA-98), movie nights (MEDIA-99), going on elsewhere (PLAY-49) and an account's own data (USERS-45).</summary>
public sealed class NightsAndPlayersTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _radarr, _sonarr, _lidarr;
    private readonly Dictionary<string, int> _ids = [];

    public NightsAndPlayersTests() => _app = new(clock: _clock);

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json("""
                [{"id": 1, "title": "Alien", "year": 1979, "tmdbId": 348, "certification": "R", "hasFile": true, "runtime": 117, "genres": ["Comedy"]},
                 {"id": 2, "title": "Up", "year": 2009, "tmdbId": 14160, "certification": "PG", "hasFile": true, "runtime": 96, "genres": ["Comedy"]},
                 {"id": 3, "title": "Airplane!", "year": 1980, "tmdbId": 813, "certification": "PG", "hasFile": true, "runtime": 88, "genres": ["Comedy"]}]
                """),
            "series" => Json("""[{"id": 7, "title": "Bluey", "tvdbId": 353546, "certification": "TV-Y", "nextAiring": "2027-01-02T09:00:00Z", "genres": ["Comedy"], "runtime": 7, "statistics": {"episodeFileCount": 3}}]"""),
            "episode" => Json("""
                [{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1}, {"id": 72, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 2, "hasFile": true, "episodeFileId": 2, "runtime": 28},
                 {"id": 73, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 3, "hasFile": true, "episodeFileId": 3}, {"id": 70, "seriesId": 7, "seasonNumber": 0, "episodeNumber": 1, "hasFile": true, "episodeFileId": 4},
                 {"id": 74, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 4, "hasFile": false}]
                """),
            "artist" => Json("""[{"id": 1, "artistName": "Portishead"}, {"id": 2, "artistName": "Tricky"}]"""),
            "album" => Json("""
                [{"id": 11, "title": "Dummy", "artistId": 1, "monitored": true, "releaseDate": "1994-08-22T00:00:00Z"}, {"id": 12, "title": "Later", "artistId": 1, "monitored": true, "releaseDate": "2027-06-01T00:00:00Z"},
                 {"id": 13, "title": "Fourth", "artistId": 1, "monitored": true, "releaseDate": "2027-02-01T00:00:00Z"}, {"id": 14, "title": "A single", "artistId": 1, "monitored": false, "releaseDate": "2027-01-01T00:00:00Z"}]
                """),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        (_radarr, _sonarr, _lidarr) = (await Create("radarr"), await Create("sonarr"), await Create("lidarr"));
        await Db(async db =>
        {
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            foreach (var n in new[] { 1, 2 }) db.Songs.Add(new() { InstanceId = _lidarr, TrackId = n, ArtistId = 1, AlbumId = 1, Title = n == 1 ? "Roads" : "Glory Box", Artist = "Portishead", Album = "Dummy" });
            await db.SaveChangesAsync();
            foreach (var u in await db.Users.ToListAsync()) _ids[u.Username] = u.Id;
        });
        (_anna, _kid) = (await SignIn("anna"), await SignIn("kid"));
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task Db(Func<HuntarrDb, Task> what)
    {
        using var scope = _app.Services.CreateScope();
        await what(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }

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

    [Fact]
    public async Task What_is_not_for_me_is_left_out_of_what_is_suggested_to_me_only()
    {
        var path = $"/api/media/{_radarr}/hidden/3";
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", path)).Status);
        async Task<bool> Hidden(HttpClient who) => (bool)(await Send(who, "GET", $"/api/media/{_radarr}/rating/3")).Body!["hidden"]!;
        Assert.Equal((true, false), (await Hidden(_anna), await Hidden(_admin)));
        Assert.Equal("Airplane!", string.Join(",", (await Send(_anna, "GET", "/api/media/titles")).Body!["titles"]!.AsArray().Where(t => (bool)t!["hidden"]!).Select(t => (string)t!["title"]!)));
        Assert.Equal("Airplane!", (string)(await Send(_anna, "GET", "/api/media/ratings")).Body!["hidden"]!.AsArray().Single()!["title"]!);

        async Task<int> Pool(HttpClient who, string code) => (await Send(who, "POST", $"/api/media/picks/{code}/join")).Body!["titles"]!.AsArray().Count;
        var code = (string)(await Send(_admin, "POST", "/api/media/picks", new { kind = "movie", unseen = false })).Body!["code"]!;
        Assert.Equal((3, 2), (await Pool(_admin, code), await Pool(_anna, code)));

        await Send(_anna, "DELETE", path);
        Assert.False(await Hidden(_anna));
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "PUT", $"/api/media/{Guid.NewGuid()}/hidden/3")).Status);
    }

    [Fact]
    public async Task Continue_watching_says_how_much_is_left()
    {
        await Send(_anna, "PUT", $"/api/media/{_sonarr}/watched", new { series_id = 7, episode_id = 71, watched = true });
        var card = (await Send(_anna, "GET", "/api/media/home")).Body!["continue"]!.AsArray().Single()!;
        Assert.Equal((2, 35), ((int)card["left"]!, (int)card["left_minutes"]!)); // 28 of its own, 7 of the show; not the special, nor what isn't here
    }

    [Fact]
    public async Task A_movie_night_is_planned_answered_reminded_of_and_started()
    {
        const string nights = "/api/media/nights";
        var at = _clock.GetUtcNow().AddHours(8);
        object Plan(int item, DateTimeOffset when, params string[] who) => new { instance_id = _radarr, item_id = item, at = when, users = who.Select(w => _ids[w]).ToArray(), note = "Bring popcorn" };
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", nights, Plan(2, at.AddDays(-1), "kid"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", nights, Plan(1, at, "kid"))).Status); // over the kid's age limit, so there is nobody to ask
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_kid, "POST", nights, Plan(1, at, "anna"))).Status);
        var id = (long)(await Send(_anna, "POST", nights, Plan(2, at, "kid", TestApp.Username))).Body!["id"]!;

        async Task<JsonNode?> Night(HttpClient who) => (await Send(who, "GET", nights)).Body!.AsArray().SingleOrDefault();
        async Task<List<string>> Told(string who)
        {
            List<string> all = [];
            await Db(async db => all = await db.InboxMessages.Where(m => m.UserId == _ids[who]).OrderBy(m => m.Id).Select(m => m.Title).ToListAsync());
            return all;
        }
        Assert.Equal(["anna invites you to Up (2009)"], await Told("kid"));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_kid, "POST", $"{nights}/{id}/answer", new { coming = true })).Status);
        await Send(_admin, "POST", $"{nights}/{id}/answer", new { coming = false });
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "POST", $"{nights}/{id}/answer", new { coming = true })).Status); // it is hers
        var night = await Night(_anna);
        Assert.Equal(("kid:true,tester:false", true, false), (string.Join(",", night!["guests"]!.AsArray().Select(g => $"{g!["name"]}:{g["coming"]!.ToJsonString()}")), (bool)night["mine"]!, (bool)night["open"]!));
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NotFound), ((await Send(_kid, "POST", $"{nights}/{id}/start")).Status, (await Send(_kid, "DELETE", $"{nights}/{id}")).Status));

        // in the calendar of who comes
        async Task<string> Feed(HttpClient who) => await _app.Api(signIn: false).GetStringAsync((string)(await Send(who, "POST", "/api/media/calendar-link")).Body!["path"]!);
        Assert.Contains("SUMMARY:Watch Up (2009) together", await Feed(_kid));
        Assert.DoesNotContain("together", await Feed(_admin));

        async Task Remind() => await Db(db => _app.Services.GetRequiredService<MovieNights>().SendReminders(db, _app.Services.GetRequiredService<WebPush>(), default));
        await Remind();
        Assert.Single(await Told("kid"));
        _clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromMinutes(5));
        await Remind();
        await Remind(); // once
        for (var i = 0; i < 100 && (await Told("kid")).Count < 2; i++) await Task.Delay(50); // the app's own check may have been first, and still be writing
        Assert.Equal(2, (await Told("kid")).Count);
        Assert.StartsWith("Up (2009) at ", (await Told("kid"))[^1]);
        Assert.Single(await Told("anna"), t => t.StartsWith("Up (2009) at ")); // the answers can come in after it
        Assert.Single(await Told(TestApp.Username)); // said no

        var links = await Task.WhenAll(new[] { _anna, _kid }.Select(async who => (string)(await Send(who, "POST", $"{nights}/{id}/start")).Body!["url"]!));
        Assert.StartsWith($"/watch/radarr/{_radarr}/2?together=", links[0]);
        Assert.Equal(links[0], links[1]); // the same room

        _clock.Advance(TimeSpan.FromHours(7));
        Assert.Null(await Night(_anna));
    }

    [Fact] // MEDIA-103
    public async Task Nights_that_were_are_kept_for_who_was_in_on_them()
    {
        const string nights = "/api/media/nights";
        async Task<string> Past(HttpClient who) => string.Join(",", (await Send(who, "GET", $"{nights}/past")).Body!.AsArray().Select(n => $"{n!["title"]}:{n["guests"]![0]!["coming"]?.ToJsonString()}:{n["open"]}"));
        foreach (var (item, hours) in new[] { (2, 2), (3, 26) })
            await Send(_anna, "POST", nights, new { instance_id = _radarr, item_id = item, at = _clock.GetUtcNow().AddHours(hours), users = new[] { _ids["kid"] } });
        await Send(_kid, "POST", $"{nights}/{(long)(await Send(_kid, "GET", nights)).Body![0]!["id"]!}/answer", new { coming = true });
        Assert.Equal("", await Past(_anna));
        _clock.Advance(TimeSpan.FromHours(9));
        Assert.Equal(("Up (2009):true:false", "Up (2009):true:false", ""), (await Past(_anna), await Past(_kid), await Past(_admin)));
        Assert.Single((await Send(_anna, "GET", nights)).Body!.AsArray());
        _clock.Advance(TimeSpan.FromHours(30));
        Assert.Equal("Airplane! (1980)::false,Up (2009):true:false", await Past(_anna)); // the last first
    }

    [Fact] // MEDIA-104
    public async Task Following_says_what_comes_next()
    {
        foreach (var path in new[] { $"{_sonarr}/follow/7", $"{_lidarr}/follow/1", $"{_lidarr}/follow/2", $"{_radarr}/follow/1" }) Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", $"/api/media/{path}")).Status);
        var all = (await Send(_anna, "GET", "/api/media/following")).Body!;
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 9, 0, 0, TimeSpan.Zero), (DateTimeOffset)all["shows"]![0]!["next"]!);
        Assert.Equal(("Fourth", null), ((string?)all["artists"]![0]!["next_title"], (string?)all["artists"]![1]!["next_title"])); // the first to come that is wanted
        Assert.Null(all["movies"]![0]!["release"]); // it is here
    }

    [Fact] // MEDIA-105
    public async Task An_entry_of_the_history_moves_to_another_day()
    {
        var watched = $"/api/media/{_radarr}/watched";
        await Send(_anna, "PUT", watched, new { movie_id = 2, watched = true, on = "2026-12-20T20:00:00Z" });
        await Send(_anna, "PUT", watched, new { movie_id = 2, watched = true, on = "2026-12-24T20:00:00Z" });
        async Task<string> Days() => string.Join(",", (await Send(_anna, "GET", "/api/media/history")).Body!["items"]!.AsArray().Select(c => $"{((DateTimeOffset)c!["at"]!).UtcDateTime:MM-dd HH}"));
        Assert.Equal("12-24 20,12-20 20", await Days());
        async Task<HttpStatusCode> Move(HttpClient who, string at, string to) => (await Send(who, "POST", $"/api/media/{_radarr}/history/move", new { movie_id = 2, at, to })).Status;
        Assert.Equal(HttpStatusCode.NotFound, await Move(_kid, "2026-12-24T20:00:00Z", "2026-12-10T20:00:00Z")); // not theirs
        Assert.Equal(HttpStatusCode.BadRequest, await Move(_anna, "2026-12-24T20:00:00Z", "2026-12-30T20:00:00Z")); // still to come
        Assert.Equal(HttpStatusCode.Conflict, await Move(_anna, "2026-12-24T20:00:00Z", "2026-12-20T20:00:00Z"));
        Assert.Equal(HttpStatusCode.NoContent, await Move(_anna, "2026-12-24T20:00:00Z", "2026-12-10T20:00:00Z")); // before the other, which is the last time now
        Assert.Equal("12-20 20,12-10 20", await Days());
        await Db(async db => Assert.Equal((new DateTime(2026, 12, 20, 20, 0, 0), new DateTime(2026, 12, 10, 20, 0, 0)), ((await db.WatchProgress.SingleAsync(p => p.ItemId == 2)).UpdatedAt, (await db.PastViewings.SingleAsync()).At)));
        Assert.Equal(HttpStatusCode.NoContent, await Move(_anna, "2026-12-10T20:00:00Z", "2026-12-24T20:00:00Z")); // Undo
        Assert.Equal("12-24 20,12-20 20", await Days());

        await Send(_anna, "PUT", $"/api/media/{_sonarr}/watched", new { series_id = 7, watched = true, on = "2026-12-01T20:00:00Z" }); // a whole show is one entry
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", $"/api/media/{_sonarr}/history/move", new { series_id = 7, at = "2026-12-01T20:00:00Z", to = "2026-12-02T20:00:00Z" })).Status);
        await Db(async db => Assert.All(await db.WatchProgress.Where(p => p.SeriesId == 7).ToListAsync(), p => Assert.Equal(2, p.UpdatedAt.Day)));
    }

    [Fact]
    public async Task Moving_a_movie_night_asks_again_who_said_no_and_tells_everybody()
    {
        var at = _clock.GetUtcNow().AddDays(1);
        var url = $"/api/media/nights/{(long)(await Send(_anna, "POST", "/api/media/nights", new { instance_id = _radarr, item_id = 2, at, users = new[] { _ids["kid"], _ids[TestApp.Username] } })).Body!["id"]!}";
        await Send(_kid, "POST", $"{url}/answer", new { coming = true });
        await Send(_admin, "POST", $"{url}/answer", new { coming = false });
        async Task<string> Guests() => string.Join(",", (await Send(_anna, "GET", "/api/media/nights")).Body![0]!["guests"]!.AsArray().Select(g => $"{g!["name"]}:{g["coming"]?.ToJsonString()}"));
        async Task<int> Told() { var n = 0; await Db(async db => n = await db.InboxMessages.CountAsync(m => m.Title == "anna moved Up (2009)")); return n; }

        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { at, note = "Bring popcorn" })).Status);
        Assert.Equal(("kid:true,tester:false", 0), (await Guests(), await Told())); // only the note
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_kid, "PUT", url, new { at, note = "" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "PUT", url, new { at = at.AddDays(-3), note = "" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { at = at.AddHours(2), note = "Later" })).Status);
        Assert.Equal(("kid:true,tester:", 2), (await Guests(), await Told()));
        await Db(async db => Assert.Equal((at.AddHours(2).UtcDateTime, "Later"), await db.MovieNights.Select(n => new ValueTuple<DateTime, string>(n.At, n.Note)).SingleAsync()));
    }

    [Fact]
    public async Task More_people_are_invited_to_a_movie_night_later()
    {
        var at = _clock.GetUtcNow().AddDays(1);
        var url = $"/api/media/nights/{(long)(await Send(_anna, "POST", "/api/media/nights", new { instance_id = _radarr, item_id = 1, at, users = new[] { _ids[TestApp.Username] } })).Body!["id"]!}";
        async Task<string> Guests() => string.Join(",", (await Send(_anna, "GET", "/api/media/nights")).Body![0]!["guests"]!.AsArray().Select(g => (string)g!["name"]!));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { at, note = "", users = new[] { _ids["kid"] } })).Status);
        Assert.Equal("tester", await Guests()); // over the kid's age limit
        await Send(_anna, "DELETE", url);

        url = $"/api/media/nights/{(long)(await Send(_anna, "POST", "/api/media/nights", new { instance_id = _radarr, item_id = 2, at, users = new[] { _ids[TestApp.Username] } })).Body!["id"]!}";
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { at, note = "", users = new[] { _ids["kid"], _ids[TestApp.Username] } })).Status);
        Assert.Equal("kid,tester", await Guests());
        await Db(async db => Assert.Equal(["anna invites you to Up (2009)"], await db.InboxMessages.Where(m => m.UserId == _ids["kid"]).Select(m => m.Title).ToListAsync())); // once
    }

    [Fact] // MEDIA-101
    public async Task A_movie_can_be_marked_as_watched_on_another_day_and_that_taken_back()
    {
        var url = $"/api/media/{_radarr}/watched";
        var (now, on) = (_clock.GetUtcNow(), _clock.GetUtcNow().AddDays(-6));
        async Task<string> History() => string.Join(",", (await Send(_anna, "GET", "/api/media/history")).Body!["items"]!.AsArray().Select(i => (now - DateTimeOffset.Parse((string)i!["at"]!, null)).Days));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "PUT", url, new { movie_id = 2, watched = true, on = now.AddDays(1) })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { movie_id = 2, watched = true, on })).Status);
        Assert.Equal("6", await History());
        await Send(_anna, "PUT", url, new { movie_id = 2, watched = true }); // and today
        await Send(_anna, "PUT", url, new { movie_id = 2, watched = true, on = on.AddDays(3) }); // and in between
        Assert.Equal("0,3,6", await History());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", url, new { movie_id = 2, watched = false, on = on.AddDays(3) })).Status);
        Assert.Equal("0,6", await History());
    }

    [Fact]
    public async Task Calling_off_a_movie_night_tells_who_would_come()
    {
        var id = (long)(await Send(_anna, "POST", "/api/media/nights", new { instance_id = _sonarr, item_id = 7, at = _clock.GetUtcNow().AddDays(1), users = new[] { _ids["kid"] } })).Body!["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "DELETE", $"/api/media/nights/{id}")).Status);
        await Db(async db =>
        {
            Assert.Equal("anna called off Bluey", (await db.InboxMessages.Where(m => m.UserId == _ids["kid"]).OrderByDescending(m => m.Id).FirstAsync()).Title);
            Assert.False(await db.MovieNightGuests.AnyAsync());
        });
    }

    [Fact]
    public async Task Another_device_takes_over_what_plays_and_only_the_accounts_own()
    {
        var (tv, url) = (Guid.NewGuid(), "/api/players");
        var playing = new { kind = "video", title = "Up", position = 61.5, duration = 5760, paused = false };
        Assert.False((bool)(await Send(_anna, "PUT", $"{url}/{tv}", playing)).Body!["wanted"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "PUT", $"{url}/{tv}", new { kind = "radio", title = "Up" })).Status);
        Assert.Equal(61.5, (double)(await Send(_anna, "GET", url)).Body!.AsArray().Single()!["position"]!);
        Assert.Empty((await Send(_kid, "GET", url)).Body!.AsArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_kid, "POST", $"{url}/{tv}/take")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "POST", $"{url}/{tv}/give", new { at = 1 })).Status); // nobody asked

        var taking = Send(_anna, "POST", $"{url}/{tv}/take");
        for (var i = 0; i < 100 && !(bool)(await Send(_anna, "PUT", $"{url}/{tv}", playing)).Body!["wanted"]!; i++) await Task.Delay(20);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "POST", $"{url}/{tv}/give", new { url = "/watch/x", at = 63 })).Status);
        var (status, given) = await taking;
        Assert.Equal((HttpStatusCode.OK, 63), (status, (int)given!["at"]!));
        Assert.Empty((await Send(_anna, "GET", url)).Body!.AsArray());
    }

    [Fact]
    public async Task A_player_that_went_quiet_is_gone_and_one_that_doesnt_answer_plays_on()
    {
        var players = new Players(_clock);
        var player = new PlayerOut(Guid.NewGuid(), "Chrome", "music", "Roads", null, 0, 300, false);
        players.Hear(1, player);
        var taking = players.Take(1, player.Id, default);
        Assert.Null(await players.Take(1, player.Id, default)); // the first to ask gets it
        _clock.Advance(Players.Wait);
        Assert.Null(await taking);
        Assert.False(players.Give(1, player.Id, default));
        Assert.Single(players.Of(1));
        _clock.Advance(Players.Silent);
        Assert.Empty(players.Of(1));
    }

    [Fact]
    public async Task An_accounts_data_goes_out_and_into_another_account_once()
    {
        const string data = "/api/media/data";
        await Send(_anna, "PUT", $"/api/media/{_radarr}/watched", new { movie_id = 2, watched = true });
        await Send(_anna, "PUT", $"/api/media/{_sonarr}/watched", new { series_id = 7, episode_id = 72, watched = true });
        await Send(_anna, "PUT", $"/api/instances/{_radarr}/watch/3/progress", new { position = 600, duration = 5280 });
        await Send(_anna, "PUT", $"/api/media/{_radarr}/rating/2", new { up = true });
        await Send(_anna, "PUT", $"/api/media/{_radarr}/hidden/1");
        foreach (var item in new[] { 3, 1 }) await Send(_anna, "PUT", $"/api/media/{_radarr}/list/{item}");
        var list = (long)(await Send(_anna, "POST", "/api/media/lists", new { name = "Friday" })).Body!["id"]!;
        await Send(_anna, "PUT", $"/api/media/{_sonarr}/lists/{list}/7");
        await Send(_anna, "POST", "/api/media/lists", new { name = "Short", rules = new { under = 100 } });
        object Song(int n) => new { instance_id = _lidarr, track_id = n, artist_id = 1, album_id = 1, title = n == 1 ? "Roads" : "Glory Box", artist = "Portishead", album = "Dummy" };
        Assert.Equal(HttpStatusCode.Created, (await Send(_anna, "POST", "/api/saved-queues", new { name = "Evening", tracks = new[] { Song(2), Song(1) } })).Status);
        await Send(_anna, "PUT", $"/api/instances/{_lidarr}/likes/1", new { title = "Roads", artist = "Portishead", album = "Dummy", artist_id = 1, album_id = 1 });

        var file = await _anna.GetByteArrayAsync(data);
        Assert.DoesNotContain(_radarr.ToString(), Encoding.UTF8.GetString(file)); // another RnHuntarr has other ids
        async Task<(HttpStatusCode Status, JsonNode? Body)> Read(HttpClient who, byte[] what, bool save)
        {
            using var res = await who.PostAsync($"{data}?save={(save ? "true" : "false")}", new ByteArrayContent(what));
            return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonNode>());
        }
        static string Counts(JsonNode? n) => string.Join(",", new[] { "history", "thumbs", "my_list", "lists", "playlists", "likes", "not_for_me", "missing_count" }.Select(k => (int)n![k]!));
        Assert.Equal("0,0,0,0,0,0,0,0", Counts((await Read(_anna, file, false)).Body)); // all here already
        Assert.Equal("3,1,2,2,1,1,1,0", Counts((await Read(_admin, file, false)).Body));
        Assert.Equal("3,1,2,2,1,1,1,0", Counts((await Read(_admin, file, true)).Body));
        Assert.Equal("0,0,0,0,0,0,0,0", Counts((await Read(_admin, file, true)).Body));
        async Task<string> Titles(HttpClient who, Func<JsonNode, bool> which) => string.Join(",", (await Send(who, "GET", "/api/media/titles")).Body!["titles"]!.AsArray().Where(t => which(t!)).Select(t => (string)t!["title"]!).Order());
        Assert.Equal("Up", await Titles(_admin, t => (bool)t["watched"]!));
        Assert.Equal("Airplane!", await Titles(_admin, t => (double)t["position"]! == 600));
        Assert.Equal("Airplane!,Alien", await Titles(_admin, t => t["listed"] is not null));
        Assert.Equal(JsonNode.Parse(file)!["my_list"]!.ToJsonString(), JsonNode.Parse(await _admin.GetByteArrayAsync(data))!["my_list"]!.ToJsonString()); // in the same order
        Assert.Equal("Glory Box,Roads", string.Join(",", JsonNode.Parse(await _admin.GetByteArrayAsync(data))!["playlists"]![0]!["songs"]!.AsArray().Select(s => (string)s!["title"]!)));

        Assert.Contains("Alien (1979)", (await Read(_kid, file, true)).Body!["missing"]!.AsArray().Select(m => (string)m!)); // what an account may not see isn't here for it
        Assert.Equal(HttpStatusCode.BadRequest, (await Read(_anna, "[1]"u8.ToArray(), true)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Read(_anna, """{"app": "rn-huntarr", "version": 2}"""u8.ToArray(), true)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Read(_anna, """{"app": "rn-huntarr", "version": 1, "history": [null, {"at": "2020-01-01T00:00:00Z"}], "lists": [{}], "playlists": [{"songs": [null]}], "likes": [{}]}"""u8.ToArray(), true)).Status);
    }
}
