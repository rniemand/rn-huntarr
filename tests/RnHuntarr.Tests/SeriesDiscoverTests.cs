using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>SDISC-01/02/03: Sonarr's Discover list from TMDB recommendations, and adding or ignoring a show from it.</summary>
public sealed class SeriesDiscoverTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Tmdb = "/3/";

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private Func<string, HttpResponseMessage?> _tmdb = _ => null;

    public SeriesDiscoverTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith(Tmdb) ? _tmdb(path) ?? TmdbAnswer(path[Tmdb.Length..])
            : path == "series" ? Json("""
                [{"title": "Old Show", "tmdbId": 10, "added": "2020-01-01T00:00:00Z"},
                 {"title": "New Show", "tmdbId": 20, "added": "2026-01-01T00:00:00Z"},
                 {"title": "No Tmdb", "tmdbId": 0, "added": "2026-06-01T00:00:00Z"}]
                """)
            : path == "importlistexclusion" ? Json("""[{"id": 1, "tvdbId": 999, "title": "Excluded Show"}]""")
            : path == "qualityprofile" ? Json("""[{"id": 1, "name": "Any"}, {"id": 6, "name": "HD-1080p"}]""")
            : path == "rootfolder" ? Json("""[{"path": "/tv"}, {"path": "/anime"}]""")
            : path == "series/lookup?term=tvdb:500" ? Json("""[{"title": "Liked", "tvdbId": 500, "seasons": []}]""")
            : path.StartsWith("series/lookup") ? Json("[]")
            : Status(HttpStatusCode.NotFound));
    }

    // TMDB, after /3/: New Show recommends Liked (also from Old Show), an owned show, an excluded one, and Other; Old Show likes Liked.
    private static HttpResponseMessage TmdbAnswer(string path) =>
        path.StartsWith("tv/20/recommendations") ? Json("""
            {"results": [{"id": 1, "name": "Liked", "first_air_date": "2019-05-01", "overview": "A show.", "poster_path": "/p1.jpg", "genre_ids": [18, 99]},
              {"id": 10, "name": "Old Show"}, {"id": 3, "name": "Excluded Show"},
              {"id": 2, "name": "Other", "first_air_date": "", "poster_path": "https://evil.example/x.jpg"}]}
            """)
        : path.StartsWith("tv/10/recommendations") ? Json("""{"results": [{"id": 2, "name": "Other"}, {"id": 1, "name": "Liked"}]}""")
        : path.StartsWith("genre/tv/list") ? Json("""{"genres": [{"id": 18, "name": "Drama"}]}""")
        : path.StartsWith("tv/1/external_ids") ? Json("""{"tvdb_id": 500}""")
        : path.StartsWith("tv/2/external_ids") ? Json("""{"tvdb_id": null}""")
        : Status(HttpStatusCode.NotFound);

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task SetTmdbKey(string key) =>
        (await _http.PutAsJsonAsync("/api/settings/general", new { tmdb_api_key = key })).EnsureSuccessStatusCode();

    [Fact] // SDISC-01
    public async Task Lists_recommended_shows_not_in_sonarr_most_recommended_first()
    {
        var id = await Create("sonarr");
        await SetTmdbKey("v3-key");
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series-discover"))!;
        Assert.True(body["configured"]!.GetValue<bool>());
        var shows = body["shows"]!.AsArray();
        Assert.Equal([1, 2], shows.Select(s => s!["tmdb_id"]!.GetValue<int>()));
        var liked = shows[0]!;
        Assert.Equal(2019, liked["year"]!.GetValue<int>());
        Assert.Equal("A show.", liked["overview"]!.GetValue<string>());
        Assert.Equal(["Drama"], liked["genres"]!.AsArray().Select(g => g!.GetValue<string>()));
        Assert.Equal(["New Show", "Old Show"], liked["similar_to"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal("https://image.tmdb.org/t/p/w92/p1.jpg", liked["poster"]!.GetValue<string>());
        Assert.Equal("https://www.themoviedb.org/tv/1", liked["link"]!.GetValue<string>());
        Assert.Null(shows[1]!["poster"]); // only TMDB image paths
        Assert.Equal(["/tv", "/anime"], body["root_folders"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Contains(_app.Arr.Requests, r => r.Url.StartsWith("https://api.themoviedb.org/3/tv/20/recommendations") && r.Url.Contains("api_key=v3-key"));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("radarr")}/series-discover")).StatusCode);
    }

    [Fact] // SDISC-01
    public async Task Without_a_key_it_is_not_configured_and_asks_tmdb_nothing()
    {
        var id = await Create("sonarr");
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series-discover"))!;
        Assert.False(body["configured"]!.GetValue<bool>());
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("themoviedb"));
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsync($"/api/instances/{id}/series-discover/1/ignore", null)).StatusCode);
    }

    [Fact] // SDISC-01
    public async Task The_key_is_write_only_and_kept_by_a_save_without_it()
    {
        await SetTmdbKey("v3-key");
        (await _http.PutAsJsonAsync("/api/settings/general", new { debug_mode = false })).EnsureSuccessStatusCode();
        var general = JsonNode.Parse(await _http.GetStringAsync("/api/settings/general"))!.AsObject();
        Assert.True(general["has_tmdb_api_key"]!.GetValue<bool>());
        Assert.DoesNotContain("v3-key", general.ToJsonString());
        await SetTmdbKey("");
        Assert.False(JsonNode.Parse(await _http.GetStringAsync("/api/settings/general"))!["has_tmdb_api_key"]!.GetValue<bool>());
    }

    [Fact] // SDISC-01
    public async Task A_v4_token_goes_in_the_header_and_tmdbs_error_is_shown()
    {
        var id = await Create("sonarr");
        await SetTmdbKey("eyJhbGciOiJIUzI1NiJ9.token");
        _tmdb = _ => Json("""{"success": false, "status_code": 7, "status_message": "Invalid API key: You must be granted a valid key."}""",
            HttpStatusCode.Unauthorized);
        using var res = await _http.GetAsync($"/api/instances/{id}/series-discover");
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        Assert.Contains("Invalid API key", JsonNode.Parse(await res.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("api_key="));
    }

    [Fact] // SDISC-02
    public async Task Add_posts_the_looked_up_show_with_the_profile_and_folder()
    {
        var id = await Create("sonarr");
        await SetTmdbKey("v3-key");
        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/series-discover/1/add", new { quality_profile_id = 6, root_folder = "/anime" });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal("Liked", post["title"]!.GetValue<string>());
        Assert.Equal(6, post["qualityProfileId"]!.GetValue<int>());
        Assert.Equal("/anime", post["rootFolderPath"]!.GetValue<string>());
        Assert.True(post["monitored"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"monitor": "all", "searchForMissingEpisodes": true}"""), post["addOptions"])); // when none is chosen
        Assert.Equal("all", post["monitorNewItems"]!.GetValue<string>());

        // no TVDB id on TMDB, an unknown folder or no profile: refused, nothing sent
        using var noTvdb = await _http.PostAsJsonAsync($"/api/instances/{id}/series-discover/2/add", new { quality_profile_id = 6 });
        using var badFolder = await _http.PostAsJsonAsync($"/api/instances/{id}/series-discover/1/add", new { quality_profile_id = 6, root_folder = "/etc" });
        using var noProfile = await _http.PostAsJsonAsync($"/api/instances/{id}/series-discover/1/add", new { });
        Assert.Equal(HttpStatusCode.NotFound, noTvdb.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badFolder.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noProfile.StatusCode);
        Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
    }

    [Theory] // SDISC-04
    [InlineData("series-discover/1", "all", "all", true)]
    [InlineData("series-discover/1", "firstSeason", "none", true)]
    [InlineData("series-discover/1", "pilot", "none", true)]
    [InlineData("series-discover/1", "lastSeason", "all", true)]
    [InlineData("series-discover/1", "future", "all", false)]
    [InlineData("series-discover/1", "none", "none", false)]
    [InlineData("series-lookup/500", "pilot", "none", true)]
    public async Task Add_downloads_only_the_chosen_episodes(string show, string monitor, string newSeasons, bool search)
    {
        var id = await Create("sonarr");
        await SetTmdbKey("v3-key");
        using var bad = await _http.PostAsJsonAsync($"/api/instances/{id}/{show}/add", new { quality_profile_id = 6, monitor = "skip" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/{show}/add", new { quality_profile_id = 6, monitor });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal((monitor, search, newSeasons), ((string)post["addOptions"]!["monitor"]!, (bool)post["addOptions"]!["searchForMissingEpisodes"]!, (string)post["monitorNewItems"]!));
    }

    [Fact] // SDISC-03
    public async Task Ignore_adds_an_import_list_exclusion()
    {
        var id = await Create("sonarr");
        await SetTmdbKey("v3-key");
        using var res = await _http.PostAsync($"/api/instances/{id}/series-discover/1/ignore", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.EndsWith("/api/v3/importlistexclusion", post.Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"tvdbId": 500, "title": "Liked"}"""), JsonNode.Parse(post.Body!)), post.Body);
    }

    [Fact] // DISC-06
    public async Task Undoing_an_ignore_removes_only_its_exclusion()
    {
        var id = await Create("sonarr");
        await SetTmdbKey("v3-key");
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "importlistexclusion" ? Task.FromResult(Json("""[{"id": 7, "tvdbId": 999}, {"id": 8, "tvdbId": 500}]"""))
            : path == "importlistexclusion/8" ? Task.FromResult(Json("{}")) : old(path, ct);
        using var res = await _http.DeleteAsync($"/api/instances/{id}/series-discover/1/ignore");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/importlistexclusion/8", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
    }
}
