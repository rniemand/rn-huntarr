using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>FIND-01/02: finding an artist, show or movie by name with the *arr's lookup, and adding a show by its TVDB id.</summary>
public sealed class LookupTests : IAsyncLifetime
{
    private const string Mbid = "5b11f4ce-a62d-471e-81fc-a69a8278c7da";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public LookupTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "artist/lookup?term=AC%2FDC%20%26%20co" ? Json($$"""
                [{"id": 4, "artistName": "AC/DC", "foreignArtistId": "{{Mbid}}", "disambiguation": "", "genres": ["Rock"]},
                 {"artistName": "No Id", "foreignArtistId": ""}]
                """)
            : path == "movie/lookup?term=heat" ? Json("""
                [{"title": "Heat", "year": 1995, "tmdbId": 949, "images": [{"coverType": "poster", "remoteUrl": "https://image.tmdb.org/t/p/original/p.jpg"}]},
                 {"id": 8, "title": "Heat 2", "year": 0, "tmdbId": 950}]
                """)
            : path == "series/lookup?term=fire" ? Json("""[{"title": "Firefly", "year": 2002, "tvdbId": 500}]""")
            : path == "series/lookup?term=tvdb:500" ? Json("""[{"title": "Firefly", "tvdbId": 500, "images": [{"coverType": "poster", "remoteUrl": "https://art.example/f.jpg"}]}]""")
            : path.StartsWith("series/lookup") ? Json("[]")
            : path == "qualityprofile" ? Json("""[{"id": 6, "name": "HD"}]""")
            : path == "rootfolder" ? Json("""[{"path": "/a"}, {"path": "/b"}]""")
            : path == "series" ? Json("{}", HttpStatusCode.Created)
            : path.EndsWith("/f.jpg") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) { Headers = { ContentType = new("image/jpeg") } } }
            : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:8989", api_key = "0123456789abcdef0123456789abcdef" });
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<JsonNode> Find(string id, string term) =>
        JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/lookup?term={Uri.EscapeDataString(term)}"))!;

    [Fact] // FIND-01
    public async Task Finds_by_name_and_marks_what_is_in_the_library()
    {
        var lidarr = await Create("lidarr");
        var body = await Find(lidarr, " AC/DC & co ");
        var artist = Assert.Single(body["results"]!.AsArray())!; // the one without an id can't be added
        Assert.Equal((Mbid, "AC/DC", $"/lidarr/{lidarr}/4"), ((string)artist["key"]!, (string)artist["title"]!, (string)artist["path"]!));
        Assert.Null(artist["comment"]);
        Assert.Equal("HD", (string)body["profiles"]![0]!["name"]!);
        Assert.Equal(["/a", "/b"], body["root_folders"]!.AsArray().Select(f => (string)f!));

        var movies = (await Find(await Create("radarr"), "heat"))["results"]!.AsArray();
        Assert.Equal(("949", 1995, "https://image.tmdb.org/t/p/w92/p.jpg"), ((string)movies[0]!["key"]!, (int)movies[0]!["year"]!, (string)movies[0]!["poster"]!));
        Assert.Null(movies[0]!["path"]);
        Assert.Null(movies[1]!["year"]);
        Assert.EndsWith("/8", (string)movies[1]!["path"]!);

        var sonarr = await Create("sonarr");
        var show = Assert.Single((await Find(sonarr, "fire"))["results"]!.AsArray())!;
        Assert.Equal(("500", $"/api/instances/{sonarr}/series-lookup/500/image"), ((string)show["key"]!, (string)show["poster"]!));
        Assert.Equal([1, 2], await _http.GetByteArrayAsync((string)show["poster"]!));
    }

    [Theory] // FIND-01
    [InlineData("")]
    [InlineData("%20")]
    public async Task An_empty_name_is_refused(string term) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/lookup?term={term}")).StatusCode);

    [Fact] // REQ-28
    public async Task Finds_by_a_link_and_refuses_one_the_app_has_nothing_for()
    {
        var respond = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => respond(path is "movie/lookup?term=imdb%3Att0113277" or "movie/lookup?term=tmdb%3A949" ? "movie/lookup?term=heat" : path, ct);
        var radarr = await Create("radarr");
        foreach (var link in new[] { "https://www.imdb.com/title/tt0113277/?ref_=x", "Heat https://www.themoviedb.org/movie/949-heat" })
            Assert.Equal("Heat", (string)(await Find(radarr, link))["results"]![0]!["title"]!);
        foreach (var (id, link) in new[] { (radarr, "https://www.themoviedb.org/tv/1437"), (await Create("sonarr"), "https://www.themoviedb.org/movie/949"), (await Create("lidarr"), "https://www.imdb.com/title/tt0113277/") })
            Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync($"/api/instances/{id}/lookup?term={Uri.EscapeDataString(link)}")).StatusCode);
    }

    [Fact] // FIND-02
    public async Task A_show_is_added_by_its_tvdb_id_without_a_tmdb_key()
    {
        var id = await Create("sonarr");
        Task<HttpResponseMessage> Add(int tvdb, object body) => _http.PostAsJsonAsync($"/api/instances/{id}/series-lookup/{tvdb}/add", body);

        Assert.Equal(HttpStatusCode.NoContent, (await Add(500, new { quality_profile_id = 6, root_folder = "/b" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Add(501, new { quality_profile_id = 6 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Add(500, new { quality_profile_id = 6, root_folder = "/etc" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Add(500, new { })).StatusCode);

        var post = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal(("Firefly", 6, "/b", true), ((string)post["title"]!, (int)post["qualityProfileId"]!, (string)post["rootFolderPath"]!,
            (bool)post["addOptions"]!["searchForMissingEpisodes"]!));
    }
}
