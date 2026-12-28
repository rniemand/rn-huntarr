using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using RnHuntarr.Media;
using RnHuntarr.Watch;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>What others liked (MEDIA-93), lists that fill themselves (MEDIA-94), streaks (MEDIA-95), watchlists from elsewhere (MEDIA-96) and reactions (WATCH-66).</summary>
public sealed class HouseholdThumbsTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _radarr, _sonarr;

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json("""
                [{"id": 1, "title": "Alien", "year": 1979, "tmdbId": 348, "certification": "R", "hasFile": true, "runtime": 117, "genres": ["Horror"]},
                 {"id": 2, "title": "Up", "year": 2009, "tmdbId": 14160, "certification": "PG", "hasFile": true, "runtime": 96, "genres": ["Comedy"]},
                 {"id": 3, "title": "Airplane!", "year": 1980, "tmdbId": 813, "certification": "PG", "hasFile": true, "runtime": 88, "genres": ["Comedy"]},
                 {"id": 4, "title": "Clue", "year": 1985, "tmdbId": 15196, "certification": "PG", "hasFile": false, "runtime": 94, "genres": ["Comedy"]}]
                """),
            "series" => Json("""[{"id": 7, "title": "Bluey", "tvdbId": 353546, "certification": "TV-Y", "genres": ["Comedy"], "runtime": 7, "statistics": {"episodeFileCount": 1}}]"""),
            "episode" => Json("""[{"id": 71, "seriesId": 7, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 1}]"""),
            _ => Json("[]"),
        });
        _admin = _app.Api();
        (_radarr, _sonarr) = (await Create("radarr"), await Create("sonarr"));
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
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

    [Fact]
    public async Task A_thumb_up_is_seen_by_others_only_when_its_account_shows_it()
    {
        var path = $"/api/media/{_radarr}/rating/2";
        async Task<string> Others(HttpClient who) => string.Join(",", (await Send(who, "GET", path)).Body!["others"]!.AsArray());
        await Send(_anna, "PUT", path, new { up = true });
        await Send(_kid, "PUT", path, new { up = false });
        Assert.Equal("", await Others(_admin));
        foreach (var who in new[] { _anna, _kid }) Assert.Equal(HttpStatusCode.NoContent, (await Send(who, "PUT", "/api/user/thumbs", new { shown = true })).Status);
        Assert.True((bool)(await Send(_anna, "GET", "/api/user/thumbs")).Body!["shown"]!);
        Assert.Equal(("anna", ""), (await Others(_admin), await Others(_anna))); // not a thumb down, and not your own
        await Send(_anna, "PUT", "/api/user/thumbs", new { shown = false });
        Assert.Equal("", await Others(_admin));
    }

    [Fact]
    public async Task A_list_that_fills_itself_is_right_for_whoever_looks()
    {
        const string lists = "/api/media/lists";
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", lists, new { name = "x", rules = new { limit = 0 } })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(_anna, "POST", lists, new { name = "x", rules = new { order = "odd" } })).Status);
        var id = (long)(await Send(_anna, "POST", lists, new { name = "Short comedies", shared = true, rules = new { genre = "comedy", seen = "unwatched", under = 100, order = "newest" } })).Body!["id"]!;
        async Task<string> On(HttpClient who) => string.Join(",", (await Send(who, "GET", lists)).Body![0]!["items"]!.AsArray().Select(i => (int)i!["item_id"]!));
        Assert.Equal("comedy", (string)(await Send(_admin, "GET", lists)).Body![0]!["rules"]!["genre"]!); // what it says it fills itself with
        Assert.Equal("2,3,7", await On(_anna)); // Clue isn't here
        Assert.Equal(HttpStatusCode.Conflict, (await Send(_anna, "PUT", $"/api/media/{_radarr}/lists/{id}/1")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(_anna, "PUT", $"{lists}/{id}/order", new { items = Array.Empty<object>() })).Status);

        // what was just watched has left the list, and the next one is still the one after it
        await Send(_anna, "PUT", $"/api/media/{_radarr}/watched", new { movie_id = 2, watched = true });
        Assert.Equal(("3,7", "2,3,7"), (await On(_anna), await On(_admin)));
        Assert.Equal(3, (int)(await Send(_anna, "GET", $"{lists}/{id}/next?instance_id={_radarr}&item_id=2")).Body!["item_id"]!);
        Assert.Equal(71, (int)(await Send(_anna, "GET", $"{lists}/{id}/next?instance_id={_radarr}&item_id=3")).Body!["item_id"]!);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", $"{lists}/{id}", new { name = "Shows", shared = true, rules = new { kind = "show" } })).Status);
        Assert.Equal("7", await On(_anna));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", $"{lists}/{id}", new { name = "Still", shared = true })).Status); // an older page: its rules stay
        Assert.Equal("7", await On(_anna));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(_anna, "PUT", $"{lists}/{id}", new { name = "Scary", shared = true, rules = new { genre = "Horror" } })).Status);
        Assert.Equal(("1", ""), (await On(_anna), await On(_kid))); // over the age limit
    }

    [Fact]
    public async Task A_watchlist_goes_on_My_List_when_asked_to()
    {
        var file = Encoding.UTF8.GetBytes("""
            [{"rank": 1, "listed_at": "2024-01-02T20:00:00Z", "type": "movie", "movie": {"title": "Clue", "year": 1985, "ids": {"tmdb": 15196}}},
             {"rank": 2, "type": "show", "show": {"title": "Bluey", "ids": {"tvdb": 353546}}}, {"rank": 3, "type": "show", "show": {"title": "Lost", "year": 2004, "ids": {"tvdb": 73739}}}, 5]
            """);
        async Task<JsonNode> Import(string query)
        {
            using var res = await _anna.PostAsync($"/api/media/history/import?name=watchlist.json&{query}", new ByteArrayContent(file));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<JsonNode>())!["watchlist"]!;
        }
        async Task<string> Mine() => string.Join(",", (await Send(_anna, "GET", "/api/media/titles")).Body!["titles"]!.AsArray().Where(t => t!["listed"] is not null).OrderByDescending(t => (string)t!["listed"]!).Select(t => (string)t!["title"]!).Order());
        var first = await Import("save=false");
        Assert.Equal((2, 2, 1), ((int)first["here"]!, (int)first["new"]!, (int)first["missing_count"]!));
        Assert.Equal(("Lost", "show", 73739), ((string)first["missing"]![0]!["title"]!, (string)first["missing"]![0]!["kind"]!, (int)first["missing"]![0]!["key"]!));
        await Import("save=true");
        Assert.Equal("", await Mine());
        await Import("save=true&list=true");
        Assert.Equal("Bluey,Clue", await Mine());
        Assert.Equal(0, (int)(await Import("save=true&list=true"))["new"]!);
    }

    [Fact]
    public void A_streak_is_the_most_days_in_a_row()
    {
        static DateOnly Day(int d) => new(2024, 3, d);
        Assert.Equal((0, 1, 3), (Viewing.Streak([]), Viewing.Streak([Day(4), Day(4)]), Viewing.Streak([Day(9), Day(1), Day(2), Day(5), Day(6), Day(7), Day(6)])));
    }

    [Fact]
    public void A_reaction_shows_for_a_while_and_leaves_the_clock_alone()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var room = new Together(clock).Start(new("radarr", Guid.NewGuid(), 1, "Up"), 10, false)!;
        var kim = room.Join("kim")!.Value;
        room.React(Guid.NewGuid(), "heart"); // not in it
        room.React(kim, "heart");
        var before = room.Now();
        Assert.Equal([new(1, "kim", "heart")], before.Reactions);
        room.React(kim, "clap");
        var now = room.Now();
        Assert.True(now.Version > before.Version);
        Assert.Equal((before.Position, before.Running, 2), (now.Position, now.Running, now.Reactions.Count));
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Empty(room.Now().Reactions);
        for (var i = 0; i < 100; i++) room.React(kim, "wow");
        Assert.Equal(20, room.Now().Reactions.Count);
    }
}
