using System.Net;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>LIB-01/03: a Sonarr instance's series and episodes and a Radarr instance's movies, read through RnHuntarr (fixtures from Sonarr 4.0.20).</summary>
public sealed class LibraryTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public LibraryTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "series" ? Json(Fixture("sonarr/series.json"))
            : path == "episode?seriesId=1" ? Json(Fixture("sonarr/episode-series1.json"))
            : path == "movie" ? Json(Fixture("radarr/movie.json"))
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
