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

/// <summary>C6: the calendar and Discover come from the cache (Discover for an hour); Clear library cache (CACHE-09);
/// the daily prune (CACHE-10).</summary>
public sealed class CacheExtrasTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public CacheExtrasTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            _ when path.StartsWith("calendar?", StringComparison.Ordinal) => Json("""[{"id": 5, "title": "Film", "year": 2026, "monitored": true}]"""),
            _ when path.StartsWith("importlist/movie?", StringComparison.Ordinal) => Json("""[{"tmdbId": 9, "title": "New", "year": 2026}]"""),
            "qualityprofile" => Json("""[{"id": 1, "name": "HD"}]"""),
            "rootfolder" => Json("""[{"path": "/movies"}]"""),
            "movie/5" => Json("""{"id": 5, "title": "Film", "monitored": true}"""),
            _ => Json("[]"),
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

    private async Task<string?> State(string url)
    {
        using var res = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return res.Headers.TryGetValues("X-Cache", out var v) ? v.Single() : null;
    }

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    [Fact]
    public async Task The_calendar_and_discover_are_cached_discover_for_an_hour()
    {
        var id = await Create();
        var month = $"/api/instances/{id}/calendar?start=2026-12-01T00:00:00Z&end=2027-01-01T00:00:00Z";
        Assert.Equal("live", await State(month));
        Assert.Equal("fresh", await State(month));
        Assert.Equal("live", await State($"/api/instances/{id}/calendar?start=2027-01-01T00:00:00Z&end=2027-02-01T00:00:00Z")); // another range

        Assert.Equal("live", await State($"/api/instances/{id}/discover"));
        _clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal("fresh", await State($"/api/instances/{id}/discover"));
        Assert.Equal("stale", await State(month));
        _clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal("stale", await State($"/api/instances/{id}/discover"));

        using var monitored = await _http.PutAsync($"/api/instances/{id}/movies/5/monitored", JsonContent.Create(new { monitored = false }));
        Assert.Equal(HttpStatusCode.NoContent, monitored.StatusCode);
        Assert.Equal("live", await State(month)); // a monitored flip invalidates calendar/*
    }

    [Fact] // CACHE-09
    public async Task Clear_library_cache_deletes_every_entry()
    {
        var id = await Create();
        await State($"/api/instances/{id}/discover");
        Assert.NotEmpty(Db().ArrCache);

        using var res = await _http.DeleteAsync("/api/library-cache");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Empty(Db().ArrCache);
        Assert.Equal("live", await State($"/api/instances/{id}/discover"));
    }

    [Fact] // CACHE-10, CACHE-08 (shape)
    public async Task The_daily_prune_drops_unread_calendar_and_old_shape_entries()
    {
        var id = Guid.Parse(await Create());
        var now = _clock.GetUtcNow().UtcDateTime;
        using (var db = Db())
        {
            db.ArrCache.AddRange(
                new ArrCacheEntry { InstanceId = id, Key = "movies", Json = "[]", Shape = ArrCache.Shape, FetchedAt = now, ReadAt = now.AddDays(-29) },
                new ArrCacheEntry { InstanceId = id, Key = "movie/1", Json = "{}", Shape = ArrCache.Shape, FetchedAt = now, ReadAt = now.AddDays(-31) },
                new ArrCacheEntry { InstanceId = id, Key = "calendar/a/b", Json = "[]", Shape = ArrCache.Shape, FetchedAt = now, ReadAt = now.AddDays(-3) },
                new ArrCacheEntry { InstanceId = id, Key = "calendar/c/d", Json = "[]", Shape = ArrCache.Shape, FetchedAt = now, ReadAt = now.AddDays(-1) },
                new ArrCacheEntry { InstanceId = id, Key = "discover", Json = "{}", Shape = ArrCache.Shape - 1, FetchedAt = now, ReadAt = now });
            await db.SaveChangesAsync();
        }

        Assert.Equal(3, await ArrCache.Prune(Db(), _clock));
        Assert.Equal(["calendar/c/d", "movies"], Db().ArrCache.Select(e => e.Key).AsEnumerable().Order());
    }
}
