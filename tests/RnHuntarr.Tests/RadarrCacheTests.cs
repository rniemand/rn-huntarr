using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CACHE-01..07 for Radarr: the movie list and movie page come from the cache, and every Radarr write invalidates what it touched.</summary>
public sealed class RadarrCacheTests : IAsyncDisposable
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
                _ => Json("{}"), // the writes: PUT movie/1, DELETE moviefile/1, POST movie, POST exclusions, PUT movie/editor…
            });
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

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
        { "DELETE", "movies/1/file", ["movies", "movie/1", "calendar/x"] },
        { "DELETE", "movies/2", ["movies", "movie/2", "discover", "calendar/x"] },
        { "POST", "discover/603/add", ["movies", "discover", "calendar/x"] },
        { "POST", "discover/603/ignore", ["discover"] },
        { "POST", "upgrades/1/ignore", ["movies", "movie/1", "calendar/x"] },
        { "POST", "missing/2/ignore", ["movies", "movie/2", "calendar/x"] },
    };

    [Theory, MemberData(nameof(Writes))] // CACHE-04: §6, Radarr rows
    public async Task Each_radarr_write_invalidates_exactly_what_it_touched(string method, string path, string[] invalid)
    {
        var id = await Create();
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(id));
        var cache = _app.Services.GetRequiredService<ArrCache>();
        string[] keys = ["movies", "movie/1", "movie/2", "calendar/x", "discover", "other"];
        foreach (var key in keys) await cache.Get(instance, key, false, _ => Task.FromResult(0), CancellationToken.None);

        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/instances/{id}/{path}")
        {
            Content = JsonContent.Create<object>(path.EndsWith("monitored") ? new { monitored = false } : new { quality_profile_id = 1 }),
        };
        using var res = await _http.SendAsync(request);
        Assert.True(res.IsSuccessStatusCode, $"{method} {path}: {res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal(invalid.Order(), Db().ArrCache.Where(e => e.Invalid).Select(e => e.Key).AsEnumerable().Order());
    }

    /// <summary>CACHE-08: the record types stored in the cache. Changing one without bumping <see cref="ArrCache.Shape"/> would
    /// deserialise old rows with the new fields missing.</summary>
    [Fact]
    public void Cached_shapes_change_only_with_a_shape_bump()
    {
        Type[] cached = [typeof(List<RadarrMovieIn>)];
        var signature = string.Join("\n", cached.Select(t => Signature(t, [])));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..16];
        Assert.True(Shapes.GetValueOrDefault(ArrCache.Shape) == hash,
            $"A cached record changed shape. Bump ArrCache.Shape and record {ArrCache.Shape + 1} => \"{hash}\" here.\n{signature}");
    }

    private static readonly Dictionary<int, string> Shapes = new() { [1] = "338A34FF3B380CAE" };

    private static string Signature(Type t, HashSet<Type> seen)
    {
        if (t.IsGenericType) return $"{t.Name}<{string.Join(",", t.GetGenericArguments().Select(a => Signature(a, seen)))}>";
        if (t.Namespace?.StartsWith("RnHuntarr") != true || !seen.Add(t)) return t.Name;
        return $"{t.Name}{{{string.Join(";", t.GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}:{Signature(p.PropertyType, seen)}"))}}}";
    }
}
