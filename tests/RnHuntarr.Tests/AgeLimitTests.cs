using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>USERS-36: an account with an age limit sees, finds and plays only what is rated for it.</summary>
public sealed class AgeLimitTests : IAsyncLifetime
{
    private const string Movies = """
        [{"id": 1, "title": "Dune Kids", "year": 2021, "hasFile": true, "certification": "PG", "tmdbId": 11, "movieFile": {"id": 51, "movieId": 1, "path": "/m/1.mkv"}, "images": [{"coverType": "poster", "url": "/MediaCover/1/poster.jpg"}]},
         {"id": 2, "title": "Dune Dark", "year": 2022, "hasFile": true, "certification": "R", "tmdbId": 12, "movieFile": {"id": 52, "movieId": 2, "path": "/m/2.mkv"}},
         {"id": 3, "title": "Dune Unrated", "year": 2023, "hasFile": true, "tmdbId": 13, "movieFile": {"id": 53, "movieId": 3, "path": "/m/3.mkv"}}]
        """;
    private const string Shows = """
        [{"id": 1, "title": "Dune Cartoon", "certification": "TV-Y7", "tvdbId": 21, "statistics": {"episodeFileCount": 1}},
         {"id": 2, "title": "Dune Horror", "certification": "TV-MA", "tvdbId": 22, "statistics": {"episodeFileCount": 1}}]
        """;
    private readonly TestApp _app = new();
    private readonly HttpClient _admin;
    private HttpClient _child = null!;
    private string _radarr = "", _sonarr = "";

    public AgeLimitTests()
    {
        _admin = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.Split('?')[0] switch
        {
            "movie" => Json(Movies),
            "series" => Json(Shows),
            "series/lookup" => Json(path.EndsWith("22") ? """[{"tvdbId": 22, "title": "Dune Horror", "certification": "TV-MA"}]""" : """[{"tvdbId": 21, "title": "Dune Cartoon", "certification": "TV-Y7"}]"""),
            "movie/lookup" => Json(Movies.TrimEnd()[..^1] + """, {"title": "Dune New", "year": 2026, "tmdbId": 14, "certification": "PG"}]"""),
            var p when p.StartsWith("moviefile/5") => Json($$"""{"id": {{p[10..]}}, "movieId": {{p[^1]}}, "path": "/m/{{p[^1]}}.mkv"}"""),
            var p when p.StartsWith("episodefile/7") => Json($$"""{"id": {{p[12..]}}, "seriesId": {{p[^1]}}, "path": "/t/{{p[^1]}}.mkv"}"""),
            var p when p.StartsWith("episode/3") => Json($$"""{"id": {{p[8..]}}, "seriesId": {{p[^1]}}, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "episodeFileId": 7{{p[^1]}} }"""),
            "calendar" when path.Contains("includeSeries") => Json("""[{"id": 31, "seriesId": 1, "monitored": true}, {"id": 32, "seriesId": 2, "monitored": true}]"""),
            "calendar" => Json("""[{"id": 1, "title": "Dune A", "monitored": true}, {"id": 2, "title": "Dune B", "monitored": true}, {"id": 4, "title": "Dune C", "monitored": false}]"""),
            "episode" or "episodefile" or "qualityprofile" => Json("[]"),
            _ => Json("{}"),
        });
    }

    public async Task InitializeAsync()
    {
        _radarr = await Create("radarr");
        _sonarr = await Create("sonarr");
        (await _admin.PostAsJsonAsync("/api/users", new { username = "child", password = "first-password-1", role = "user", max_age = 12 })).EnsureSuccessStatusCode();
        _child = _app.Api(signIn: false);
        (await _child.PostAsJsonAsync("/api/auth/login", new { username = "child", password = "first-password-1" })).EnsureSuccessStatusCode();
        (await _child.PutAsJsonAsync("/api/user/password", new { current_password = "first-password-1", new_password = "second-password-2" })).EnsureSuccessStatusCode();
    }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _admin.PostAsJsonAsync($"/api/apps/{app}/instances", new { name = app, api_url = $"http://{app}:1", api_key = "0123456789abcdef0123456789abcdef" });
        return (string)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!;
    }

    private static async Task<string> Named(HttpClient client, string path, string? list = null)
    {
        var node = JsonNode.Parse(await client.GetStringAsync(path))!;
        return string.Join(", ", (list is null ? node : node[list]!).AsArray().Select(t => (string)t!["title"]!).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("G", 0)]
    [InlineData("tv-pg", 10)]
    [InlineData("PG-13", 13)]
    [InlineData("12A", 12)]
    [InlineData("FSK 16", 16)]
    [InlineData("MA15+", 15)]
    [InlineData("TV-MA", 17)]
    [InlineData("NC-17", 18)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("NR", null)]
    [InlineData("Not Rated", null)]
    [InlineData("1999", null)]
    [InlineData("99", null)]
    public void A_rating_says_from_what_age(string? rating, int? age) => Assert.Equal(age, AgeLimit.AgeOf(rating));

    [Fact]
    public async Task Lists_and_search_leave_out_what_is_not_for_the_age()
    {
        Assert.Equal("Dune Cartoon, Dune Dark, Dune Horror, Dune Kids, Dune Unrated", await Named(_admin, "/api/media/titles", "titles"));
        Assert.Equal("Dune Cartoon, Dune Kids", await Named(_child, "/api/media/titles", "titles"));
        Assert.Equal("Dune Cartoon, Dune Kids", await Named(_child, "/api/search?q=dune"));
        Assert.Contains("Dune Dark", await Named(_admin, "/api/search?q=dune"));

        var id = (int)JsonNode.Parse(await _admin.GetStringAsync("/api/users"))!.AsArray().Single(u => (string)u!["username"]! == "child")!["id"]!;
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync($"/api/users/{id}/max-age", new { max_age = 18 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _child.PutAsJsonAsync($"/api/users/{id}/max-age", new { max_age = (int?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync($"/api/users/{id}/max-age", new { max_age = (int?)null })).StatusCode);
        Assert.Contains("Dune Dark", await Named(_child, "/api/media/titles", "titles")); // at once, without signing in again
    }

    [Fact]
    public async Task What_names_one_title_is_refused_too()
    {
        // each with a title that is allowed and one that isn't
        foreach (var (method, path, good, bad) in new[]
        {
            ("GET", $"/api/instances/{_radarr}/movies/", "1", "2"), ("GET", $"/api/instances/{_radarr}/movies/", "1", "3"),
            ("GET", $"/api/instances/{_sonarr}/series/", "1", "2"), ("GET", $"/api/instances/{_sonarr}/series/", "1/episodes", "2/episodes"),
            ("GET", $"/api/instances/{_sonarr}/series/", "1/episodes/31/picture", "2/episodes/32/picture"),
            ("GET", $"/api/instances/{_radarr}/cover/", "1/poster.jpg", "2/poster.jpg"),
            ("GET", $"/api/instances/{_sonarr}/watch/continue?series_id=", "1", "2"),
            ("POST", $"/api/instances/{_radarr}/watch/", "1", "2"), ("POST", $"/api/instances/{_sonarr}/watch/", "31", "32"),
            ("GET", $"/api/instances/{_radarr}/videofiles/", "51/download", "52/download"), ("POST", $"/api/instances/{_sonarr}/videofiles/", "71/subtitles", "72/subtitles"),
            ("GET", $"/api/instances/{_sonarr}/series-lookup/", "21/image", "22/image"),
            ("PUT", $"/api/media/{_radarr}/follow/", "1", "2"), ("PUT", $"/api/media/{_sonarr}/follow/", "1", "2"), ("GET", $"/api/media/{_radarr}/coming/", "1", "2"),
        })
        {
            Assert.False(await Refused(_child, method, path + good), path + good);
            Assert.True(await Refused(_child, method, path + bad), path + bad);
            Assert.False(await Refused(_admin, method, path + bad), path + bad);
        }

        static async Task<bool> Refused(HttpClient client, string method, string url)
        {
            using var request = new HttpRequestMessage(new(method), url);
            if (method == "POST") request.Content = JsonContent.Create(new { });
            using var res = await client.SendAsync(request);
            var refused = (await res.Content.ReadAsStringAsync()).Contains(AgeLimit.Refused);
            Assert.True(!refused || res.StatusCode == HttpStatusCode.NotFound);
            return refused;
        }
    }

    [Fact]
    public async Task Others_can_not_be_asked_for_either()
    {
        Assert.Equal("Dune Kids, Dune New", await Named(_child, "/api/media/requests/search?kind=movie&term=dune", "results"));
        using var res = await _child.PostAsJsonAsync("/api/media/requests", new { instance_id = _radarr, key = 12 });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        using var allowed = await _child.PostAsJsonAsync("/api/media/requests", new { instance_id = _radarr, key = 14 });
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
    }

    [Fact] // CAL-03
    public async Task The_calendar_leaves_out_what_is_not_for_the_age_and_a_user_what_is_not_monitored()
    {
        async Task<string> Ids(HttpClient who, string app) => string.Join(' ', JsonNode.Parse(await who.GetStringAsync($"/api/instances/{app}/calendar?start=2026-12-01T00:00:00Z&end=2027-01-01T00:00:00Z"))!.AsArray().Select(e => $"{e!["id"]}"));
        Assert.Equal(("1 2 4", "1"), (await Ids(_admin, _radarr), await Ids(_child, _radarr)));
        Assert.Equal(("31 32", "31"), (await Ids(_admin, _sonarr), await Ids(_child, _sonarr)));
    }

    /// <summary>A new endpoint open to users that takes a title must be gated, or be one of these, which can't tell anything of it.</summary>
    [Fact]
    public void Every_endpoint_of_an_instance_open_to_users_is_gated_or_known_to_be_harmless()
    {
        string[] music = ["trackfiles", "albums", "artists", "shuffle", "song-filters", "songs", "lyrics", "likes", "dislikes", "ratings", "plays", "skipped-artists", "skipped-albums", "artist-discover", "album-lookup"];
        string[] own = ["PUT /api/instances/{id}/watch/{itemId}/progress", "GET /api/instances/{id}/watch", // the account's own places, by number
            "GET /api/instances/{id}/calendar"]; // leaves them out itself: The_calendar_leaves_out
        var open = UserAccess.OpenToUsers.Where(n => n.Contains("/api/instances/{id}/") && !AgeLimit.OneTitle.Contains(n) && !own.Contains(n) && !music.Contains(n.Split('/')[4]));
        Assert.Empty(open);
        Assert.Empty(AgeLimit.OneTitle.Except(UserAccess.OpenToUsers)); // a renamed route would open without a word
    }

    [Fact] // USERS-37
    public async Task An_admin_can_say_from_what_age_one_title_is()
    {
        async Task<HttpStatusCode> Set(HttpClient who, string instance, int item, int? age) { using var res = await who.PutAsJsonAsync($"/api/media/{instance}/age/{item}", new { age }); return res.StatusCode; }
        var unrated = $"/api/instances/{_radarr}/movies/3";
        Assert.Contains(AgeLimit.Refused, await (await _child.GetAsync(unrated)).Content.ReadAsStringAsync());
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.BadRequest), (await Set(_child, _radarr, 3, 0), await Set(_admin, _radarr, 3, 19)));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (await Set(_admin, _radarr, 3, 12), await Set(_admin, _sonarr, 1, 18)));
        Assert.Equal("Dune Kids, Dune Unrated", await Named(_child, "/api/media/titles", "titles")); // the cartoon is hidden though its rating allows it
        Assert.Equal("Dune Kids, Dune Unrated", await Named(_child, "/api/search?q=dune"));
        Assert.Equal((false, HttpStatusCode.NotFound), ((await (await _child.GetAsync(unrated)).Content.ReadAsStringAsync()).Contains(AgeLimit.Refused), (await _child.GetAsync($"/api/instances/{_sonarr}/series/1")).StatusCode));
        var said = JsonNode.Parse(await _admin.GetStringAsync($"/api/media/{_sonarr}/age/1"))!;
        Assert.Equal((18, "TV-Y7", 7, true), ((int)said["age"]!, (string)said["rating"]!, (int)said["rated"]!, (bool)said["limits"]!));

        await Set(_admin, _radarr, 3, null);
        Assert.Equal("Dune Kids", await Named(_child, "/api/media/titles", "titles"));
    }
}
