using System.Net;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LIB-01/03/05: a Sonarr instance's series and episodes, a Radarr instance's movies and a Lidarr instance's artists and albums, read through RnHuntarr (fixtures from Sonarr 4.0.20).</summary>
public sealed class LibraryTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    // Lidarr 2.x shapes, trimmed.
    private const string Artists = """
        [{"id": 2, "artistName": "Portishead", "status": "ended", "monitored": true,
          "statistics": {"albumCount": 2, "trackFileCount": 11, "trackCount": 22, "totalTrackCount": 22, "sizeOnDisk": 500000000}},
         {"id": 1, "artistName": "massive Attack", "status": "continuing", "monitored": false}]
        """;
    private const string Albums = """
        [{"id": 21, "title": "Third", "albumType": "Album", "releaseDate": "2008-04-28T00:00:00Z", "monitored": true,
          "statistics": {"trackFileCount": 0, "trackCount": 11, "totalTrackCount": 11, "sizeOnDisk": 0}},
         {"id": 20, "title": "Dummy", "albumType": "Album", "releaseDate": "1994-08-22T00:00:00Z", "monitored": true,
          "statistics": {"trackFileCount": 11, "trackCount": 11, "totalTrackCount": 11, "sizeOnDisk": 500000000}}]
        """;

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public LibraryTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "series" ? Json(Fixture("sonarr/series.json"))
            : path == "episode?seriesId=1" ? Json(Fixture("sonarr/episode-series1.json"))
            : path == "movie" ? Json(Fixture("radarr/movie.json"))
            : path == "artist" ? Json(Artists)
            : path == "album?artistId=2" ? Json(Albums)
            : Status(HttpStatusCode.NotFound));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances",
            System.Net.Http.Json.JsonContent.Create(new { api_url = $"http://{app}:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<(HttpStatusCode, JsonNode?)> Get(string url)
    {
        using var res = await _http.GetAsync(url);
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 ? JsonNode.Parse(raw) : null);
    }

    [Fact]
    public async Task Lists_series_by_title_and_episodes_in_order()
    {
        var id = await Create("sonarr");

        var (status, series) = await Get($"/api/instances/{id}/series");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["Firefly", "Sherlock"], series!.AsArray().Select(s => s!["title"]!.GetValue<string>()));
        Assert.Equal(2002, series[0]!["year"]!.GetValue<int>());

        var (epStatus, episodes) = await Get($"/api/instances/{id}/series/1/episodes");
        Assert.Equal(HttpStatusCode.OK, epStatus);
        var keys = episodes!.AsArray().Select(e => (e!["season_number"]!.GetValue<int>(), e["episode_number"]!.GetValue<int>())).ToList();
        Assert.NotEmpty(keys);
        Assert.Equal(keys.Order(), keys);
        Assert.Contains(episodes.AsArray(), e => e!["has_file"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Lists_radarr_movies_by_title_with_file_quality()
    {
        var id = await Create("radarr");

        var (status, movies) = await Get($"/api/instances/{id}/movies");

        Assert.Equal(HttpStatusCode.OK, status);
        var list = movies!.AsArray();
        Assert.Equal(list.Select(m => m!["title"]!.GetValue<string>()).Order(StringComparer.OrdinalIgnoreCase),
            list.Select(m => m!["title"]!.GetValue<string>()));
        var matrix = list.Single(m => m!["title"]!.GetValue<string>() == "The Matrix")!;
        Assert.Equal(("HDTV-720p", true), (matrix["quality"]!.GetValue<string>(), matrix["has_file"]!.GetValue<bool>()));
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{await Create("sonarr")}/movies")).Item1);
    }

    [Fact]
    public async Task Lists_lidarr_artists_by_name_and_albums_by_release()
    {
        var id = await Create("lidarr");

        var (status, artists) = await Get($"/api/instances/{id}/artists");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["massive Attack", "Portishead"], artists!.AsArray().Select(a => a!["artist_name"]!.GetValue<string>()));
        Assert.Equal(11, artists[1]!["statistics"]!["track_file_count"]!.GetValue<int>());

        var (_, albums) = await Get($"/api/instances/{id}/artists/2/albums");
        Assert.Equal(["Dummy", "Third"], albums!.AsArray().Select(a => a!["title"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{await Create("radarr")}/artists")).Item1);
    }

    [Fact]
    public async Task Other_apps_are_not_found_and_arr_errors_are_502()
    {
        var radarr = await Create("radarr");
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/instances/{radarr}/series")).Item1);

        var sonarr = await Create("sonarr");
        var (status, body) = await Get($"/api/instances/{sonarr}/series/99/episodes");
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("404", body!["error"]!.GetValue<string>());
    }
}
