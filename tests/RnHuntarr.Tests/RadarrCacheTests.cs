using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CACHE-01..07 for Radarr: the movie list and movie page come from the cache, and every Radarr write invalidates what it touched.</summary>
public sealed class RadarrCacheTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private bool _down;

    public RadarrCacheTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => _down ? throw new HttpRequestException(HttpRequestError.ConnectionError)
            : Task.FromResult(path switch
            {
                "movie" => Json(Fixture("radarr/movie.json")),
                "movie/1" => Json(JsonNode.Parse(Fixture("radarr/movie.json"))![0]!.ToJsonString()),
                "movie/2" => Json(JsonNode.Parse(Fixture("radarr/movie.json"))![1]!.ToJsonString()),
                "rootfolder" => Json("""[{"path": "/movies"}]"""),
                "movie/lookup/tmdb?tmdbId=603" => Json("""{"title": "The Matrix", "year": 1999, "tmdbId": 603}"""),
                "exclusions" => Json("[]"),
                _ => Json("{}"), // the writes: PUT movie/1, DELETE moviefile/1, POST movie, POST exclusions, PUT movie/editor…
            });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create()
    {
        using var res = await _http.PostAsync("/api/apps/radarr/instances", JsonContent.Create(new { api_url = "http://radarr:7878", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private int MovieReads(string path = "/api/v3/movie") =>
        _app.Arr.Requests.Count(r => r.Method == HttpMethod.Get && new Uri(r.Url).AbsolutePath == path);

    private async Task<(string? State, JsonNode Body)> Read(string url)
    {
        using var res = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (res.Headers.TryGetValues("X-Cache", out var v) ? v.Single() : null, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
    }

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    [Fact]
    public async Task Movie_list_is_served_from_the_cache_until_refreshed()
    {
        var id = await Create();
        Assert.Equal("live", (await Read($"/api/instances/{id}/movies")).State);
        Assert.Equal("fresh", (await Read($"/api/instances/{id}/movies")).State);
        Assert.Equal(1, MovieReads());

        _clock.Advance(ArrCache.FreshFor + TimeSpan.FromSeconds(1));
        Assert.Equal("stale", (await Read($"/api/instances/{id}/movies")).State);
        Assert.Equal("live", (await Read($"/api/instances/{id}/movies?refresh=true")).State);
        Assert.Equal(2, MovieReads());
        Assert.Equal("fresh", (await Read($"/api/instances/{id}/movies")).State);
    }

    [Fact]
    public async Task Movie_page_is_cached_and_favourites_are_laid_over_it()
    {
        var id = await Create();
        await Read($"/api/instances/{id}/movies/1");
        await Read($"/api/instances/{id}/movies");
        using (await _http.PutAsync($"/api/instances/{id}/movies/1/favorite", null)) { }

        var (state, movie) = await Read($"/api/instances/{id}/movies/1");
        Assert.Equal("fresh", state);
        Assert.True(movie["favorite"]!.GetValue<bool>()); // CACHE-07: RnHuntarr's own state, not cached
        Assert.True((await Read($"/api/instances/{id}/movies")).Body.AsArray().Single(m => (int)m!["id"]! == 1)!["favorite"]!.GetValue<bool>());
        Assert.Equal(1, MovieReads("/api/v3/movie/1"));
    }

    [Fact] // UI-54
    public async Task Only_the_long_lists_are_compressed()
    {
        var id = await Create();
        foreach (var (url, compressed) in new[] { ("movies", true), ("movies/1", false) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/instances/{id}/{url}");
            request.Headers.Add("Accept-Encoding", "br");
            using var res = await _http.SendAsync(request);
            Assert.Equal((HttpStatusCode.OK, compressed), (res.StatusCode, res.Content.Headers.ContentEncoding.Contains("br")));
        }
    }

    [Fact] // CACHE-13, 15
    public async Task After_a_change_only_that_movie_is_read_again_for_the_whole_list()
    {
        var id = await Create();
        await ActivatorUtilities.CreateInstance<LibraryWarmer>(_app.Services).Check(CancellationToken.None); // loaded ahead
        var before = (await Read($"/api/instances/{id}/movies")).Body.AsArray();
        var inner = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path is "movie/1" or "movie/2" ? Task.FromResult(Json($$"""{"id": {{path[6..]}}, "title": "Renamed {{path[6..]}}"}""")) : inner(path, ct);
        using (var res = await _http.PutAsJsonAsync($"/api/instances/{id}/movies/1/monitored", new { monitored = false })) Assert.True(res.IsSuccessStatusCode);
        using (var res = await _http.PutAsJsonAsync($"/api/instances/{id}/movies/edit", new { ids = new[] { 2 }, monitored = false })) Assert.True(res.IsSuccessStatusCode);

        var after = (await Read($"/api/instances/{id}/movies")).Body.AsArray();
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(["Renamed 1", "Renamed 2"], after.Where(m => (int)m!["id"]! <= 2).Select(m => m!["title"]!.GetValue<string>()).Order());
        Assert.Equal(1, MovieReads());

        // The patched list keeps its age, so the page still asks for all of it afterwards.
        _clock.Advance(ArrCache.FreshFor + TimeSpan.FromSeconds(1));
        using (var res = await _http.PutAsJsonAsync($"/api/instances/{id}/movies/1/monitored", new { monitored = true })) Assert.True(res.IsSuccessStatusCode);
        Assert.Equal("stale", (await Read($"/api/instances/{id}/movies")).State);
        Assert.Equal(1, MovieReads());
    }

    [Fact]
    public async Task Unreachable_radarr_serves_the_cached_list_with_the_error()
    {
        var id = await Create();
        await Read($"/api/instances/{id}/movies");
        _down = true;

        using var res = await _http.GetAsync($"/api/instances/{id}/movies?refresh=true");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("offline", res.Headers.GetValues("X-Cache").Single());
        Assert.Equal("Connection refused or host unreachable.", Uri.UnescapeDataString(res.Headers.GetValues("X-Cache-Error").Single()));
    }

    public static TheoryData<string, string, string[]> Writes => new()
    {
        { "PUT", "movies/1/monitored", ["movies", "movie/1", "calendar/x"] },
        { "PUT", "movies/1/quality-profile", ["movies", "movie/1", "calendar/x"] }, // LIB-66
        { "PUT", "movies/edit", ["movies", "movie/1", "movie/2", "calendar/x"] }, // LIB-68
        { "DELETE", "movies/1/file", ["movies", "movie/1", "calendar/x"] },
        { "DELETE", "movies/2", ["movies", "movie/2", "discover", "collections", "calendar/x"] },
        { "POST", "discover/603/add", ["movies", "discover", "collections", "calendar/x"] },
        { "POST", "discover/603/ignore", ["discover", "collections"] },
        { "DELETE", "discover/603/ignore", ["discover", "collections"] }, // DISC-06
        { "PUT", "collections/5/monitored", ["collections"] }, // LIB-69
        { "POST", "upgrades/1/ignore", ["movies", "movie/1", "calendar/x"] },
        { "POST", "missing/2/ignore", ["movies", "movie/2", "calendar/x"] },
    };

    [Theory, MemberData(nameof(Writes))] // CACHE-04: §6, Radarr rows
    public async Task Each_radarr_write_invalidates_exactly_what_it_touched(string method, string path, string[] invalid)
    {
        var id = await Create();
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(id));
        var cache = _app.Services.GetRequiredService<ArrCache>();
        string[] keys = ["movies", "movie/1", "movie/2", "calendar/x", "discover", "collections", "other"];
        foreach (var key in keys) await cache.Get(instance, key, false, _ => Task.FromResult(0), CancellationToken.None);

        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/instances/{id}/{path}")
        {
            Content = JsonContent.Create<object>(path.EndsWith("monitored") ? new { monitored = false }
                : path.EndsWith("/edit") ? new { ids = new[] { 1, 2 }, monitored = false } : new { quality_profile_id = 1 }),
        };
        using var res = await _http.SendAsync(request);
        Assert.True(res.IsSuccessStatusCode, $"{method} {path}: {res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal(invalid.Order(), Db().ArrCache.Where(e => e.Invalid).Select(e => e.Key).AsEnumerable().Order());
    }
}
