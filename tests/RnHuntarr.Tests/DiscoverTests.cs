using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>DISC-01/02/03: Radarr's Discover list through RnHuntarr, and adding or ignoring a movie from it (Radarr 5.x shapes, trimmed).</summary>
public sealed class DiscoverTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Lookup = """{"title": "Heat", "year": 1995, "tmdbId": 949, "images": []}""";

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public DiscoverTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "importlist/movie?includeRecommendations=true&includeTrending=true&includePopular=true" ? Json("""
                [{"tmdbId": 949, "title": "Heat", "year": 1995, "overview": "A heist.", "certification": "R", "genres": ["Crime"], "isRecommendation": true,
                  "isTrending": false, "isPopular": true, "isExcluded": false, "isExisting": false,
                  "images": [{"coverType": "fanart", "remoteUrl": "https://image.tmdb.org/t/p/original/f.jpg"},
                             {"coverType": "poster", "remoteUrl": "https://image.tmdb.org/t/p/original/p-1.jpg"}]},
                 {"tmdbId": 3, "title": "Elsewhere", "year": 2002, "images": [{"coverType": "poster", "remoteUrl": "https://evil.example/p.jpg"}]},
                 {"tmdbId": 1, "title": "Owned", "year": 2000, "isExisting": true},
                 {"tmdbId": 2, "title": "Excluded", "year": 2001, "isExcluded": true}]
                """)
            : path == "qualityprofile" ? Json("""[{"id": 1, "name": "Any", "cutoff": 1, "items": []}, {"id": 4, "name": "HD-1080p", "items": []}]""")
            : path == "rootfolder" ? Json("""[{"id": 1, "path": "/movies", "freeSpace": 1}, {"id": 2, "path": "/kids", "freeSpace": 1}]""")
            : path == "movie/lookup/tmdb?tmdbId=949" ? Json(Lookup)
            : path is "movie" or "exclusions" ? Json("{}", HttpStatusCode.Created)
            : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", JsonContent.Create(new { api_url = $"http://{app}:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    [Fact] // DISC-01
    public async Task Discover_lists_new_movies_with_profiles_and_folders()
    {
        var id = await Create("radarr");
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/discover"))!;
        var movies = body["movies"]!.AsArray();
        Assert.Equal(2, movies.Count);
        var movie = movies[0]!;
        Assert.Equal(949, movie["tmdb_id"]!.GetValue<int>());
        Assert.Equal("https://image.tmdb.org/t/p/w92/p-1.jpg", movie["poster"]!.GetValue<string>());
        Assert.Null(movies[1]!["poster"]); // DISC-04: only TMDB posters
        Assert.Equal("R", movie["certification"]!.GetValue<string>()); // DISC-05
        Assert.Null(movies[1]!["certification"]);
        Assert.True(movie["recommended"]!.GetValue<bool>());
        Assert.Equal("https://www.themoviedb.org/movie/949", movie["link"]!.GetValue<string>());
        Assert.Equal(["Any", "HD-1080p"], body["profiles"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.Equal(["/movies", "/kids"], body["root_folders"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/discover")).StatusCode);
    }

    [Fact] // DISC-02
    public async Task Add_posts_the_looked_up_movie_with_the_chosen_profile()
    {
        var id = await Create("radarr");
        using var res = await _http.PostAsJsonAsync($"/api/instances/{id}/discover/949/add", new { quality_profile_id = 4, root_folder = "/kids" });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal("Heat", post["title"]!.GetValue<string>());
        Assert.Equal(4, post["qualityProfileId"]!.GetValue<int>());
        Assert.Equal("/kids", post["rootFolderPath"]!.GetValue<string>());
        Assert.True(post["monitored"]!.GetValue<bool>());
        Assert.True(post["addOptions"]!["searchForMovie"]!.GetValue<bool>());

        // no folder given: Radarr's first; an unknown folder or no profile: refused, nothing sent
        using var first = await _http.PostAsJsonAsync($"/api/instances/{id}/discover/949/add", new { quality_profile_id = 4 });
        Assert.Equal("/movies", JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post).Body!)!["rootFolderPath"]!.GetValue<string>());
        using var badFolder = await _http.PostAsJsonAsync($"/api/instances/{id}/discover/949/add", new { quality_profile_id = 4, root_folder = "/etc" });
        using var noProfile = await _http.PostAsJsonAsync($"/api/instances/{id}/discover/949/add", new { root_folder = "/kids" });
        Assert.Equal(HttpStatusCode.BadRequest, badFolder.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noProfile.StatusCode);
        Assert.Equal(2, _app.Arr.Requests.Count(r => r.Method == HttpMethod.Post));
    }

    [Fact] // LIB-69
    public async Task Collections_show_what_is_owned_missing_ignored_and_not_out()
    {
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path switch
        {
            "collection" => Task.FromResult(Json("""
                [{"id": 5, "title": "Zed Collection", "tmdbId": 50, "monitored": false, "rootFolderPath": "/kids", "qualityProfileId": 4, "searchOnAdd": true, "movies": [
                    {"tmdbId": 14, "title": "Zed 4", "year": 0, "status": "announced"},
                    {"tmdbId": 13, "title": "Zed 3", "year": 2010, "status": "released"},
                    {"tmdbId": 12, "title": "Zed 2", "year": 2005, "status": "inCinemas", "images": [{"coverType": "poster", "remoteUrl": "https://image.tmdb.org/t/p/original/z.jpg"}]},
                    {"tmdbId": 11, "title": "Zed", "year": 2000, "status": "released"}]},
                 {"id": 6, "title": "Empty", "movies": []},
                 {"id": 7, "title": "alpha Collection", "monitored": true, "movies": [{"tmdbId": 11, "title": "Zed", "year": 2000, "status": "released"}]}]
                """)),
            "movie" => Task.FromResult(Json("""[{"id": 1, "title": "Zed", "year": 2000, "tmdbId": 11, "hasFile": true, "monitored": true}]""")),
            "exclusions" => Task.FromResult(Json("""[{"id": 1, "tmdbId": 13}, {"id": 2, "tmdbId": 11}]""")),
            "collection/5" => Task.FromResult(Json("""{"id": 5, "title": "Zed Collection", "monitored": false, "qualityProfileId": 4, "tags": [2]}""")),
            _ => old(path, ct),
        };
        var id = await Create("radarr");
        var body = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/collections"))!;
        var collections = body["collections"]!.AsArray();
        Assert.Equal(["alpha Collection", "Zed Collection"], collections.Select(c => c!["title"]!.GetValue<string>()));
        var movies = collections[1]!["movies"]!.AsArray();
        Assert.Equal([("Zed", 1, true, false), ("Zed 2", 0, true, false), ("Zed 3", 0, true, true), ("Zed 4", 0, false, false)], // an excluded movie that's in the library isn't ignored
            movies.Select(m => (m!["title"]!.GetValue<string>(), (int?)m["movie_id"] ?? 0, (bool)m["out"]!, (bool)m["ignored"]!)));
        Assert.True((bool)movies[0]!["has_file"]!);
        Assert.Equal("https://image.tmdb.org/t/p/w92/z.jpg", movies[1]!["poster"]!.GetValue<string>());
        Assert.Equal(("/kids", 4, true), (collections[1]!["root_folder"]!.GetValue<string>(), (int)collections[1]!["quality_profile_id"]!, (bool)collections[1]!["search_on_add"]!));
        Assert.Equal(["/movies", "/kids"], body["root_folders"]!.AsArray().Select(p => p!.GetValue<string>()));

        using var res = await _http.PutAsJsonAsync($"/api/instances/{id}/collections/5/monitored", new { monitored = true });
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"id": 5, "title": "Zed Collection", "monitored": true, "qualityProfileId": 4, "tags": [2]}"""), JsonNode.Parse(put.Body!)), put.Body);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/instances/{await Create("sonarr")}/collections")).StatusCode);
    }

    [Fact] // DISC-03
    public async Task Ignore_adds_an_import_list_exclusion()
    {
        var id = await Create("radarr");
        using var res = await _http.PostAsync($"/api/instances/{id}/discover/949/ignore", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var post = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.EndsWith("/api/v3/exclusions", post.Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"tmdbId": 949, "movieTitle": "Heat", "movieYear": 1995}"""), JsonNode.Parse(post.Body!)), post.Body);
    }

    [Fact] // DISC-06
    public async Task Undoing_an_ignore_removes_only_its_exclusion()
    {
        var id = await Create("radarr");
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "exclusions" ? Task.FromResult(Json("""[{"id": 7, "tmdbId": 13}, {"id": 8, "tmdbId": 949}]"""))
            : path == "exclusions/8" ? Task.FromResult(Json("{}")) : old(path, ct);
        using var res = await _http.DeleteAsync($"/api/instances/{id}/discover/949/ignore");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.EndsWith("/exclusions/8", Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Delete).Url);
    }
}
