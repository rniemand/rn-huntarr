using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>CACHE-01..07 for Sonarr: shows, a show and its episodes come from the cache, and every Sonarr write invalidates what it touched.</summary>
public sealed class SonarrCacheTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public SonarrCacheTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path switch
        {
            "series" => Json(Fixture("sonarr/series.json")),
            "series/1" => Json("""{"id": 1, "title": "Show", "year": 2020, "monitored": true, "seasons": [{"seasonNumber": 1, "monitored": true}]}"""),
            "series/2" => Json(JsonNode.Parse(Fixture("sonarr/series.json"))![1]!.ToJsonString()),
            "episode?seriesId=1" => Json(Fixture("sonarr/episode-series1.json")),
            "episodefile?seriesId=1" => Json("""[{"id": 55, "size": 1000, "seriesId": 1, "seasonNumber": 1}]"""),
            "episode/1" => Json("""{"id": 1, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 1, "hasFile": true, "monitored": true, "episodeFileId": 55}"""),
            "episode/99" => Status(HttpStatusCode.NotFound), // Sonarr can't say which show
            "rootfolder" => Json("""[{"path": "/tv"}]"""),
            "series/lookup?term=tvdb:500" => Json("""[{"title": "Liked", "tvdbId": 500, "seasons": []}]"""),
            _ when path.StartsWith("/3/tv/1/external_ids") => Json("""{"tvdb_id": 500}"""),
            _ => Json("{}"), // the writes
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create()
    {
        using var res = await _http.PostAsync("/api/apps/sonarr/instances", JsonContent.Create(new { api_url = "http://sonarr:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private int Reads(string pathAndQuery) => _app.Arr.Requests.Count(r => r.Method == HttpMethod.Get && r.Url.EndsWith("/api/v3/" + pathAndQuery));

    private async Task<string?> State(string url)
    {
        using var res = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return res.Headers.TryGetValues("X-Cache", out var v) ? v.Single() : null;
    }

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    [Fact]
    public async Task Shows_a_show_and_its_episodes_are_served_from_the_cache()
    {
        var id = await Create();
        foreach (var url in new[] { "series", "series/1", "series/1/episodes" })
        {
            Assert.Equal("live", await State($"/api/instances/{id}/{url}"));
            Assert.Equal("fresh", await State($"/api/instances/{id}/{url}"));
        }
        Assert.Equal((1, 1, 1, 1), (Reads("series"), Reads("series/1"), Reads("episode?seriesId=1"), Reads("episodefile?seriesId=1")));

        var episodes = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/series/1/episodes"))!.AsArray();
        Assert.NotEmpty(episodes); // episodes and files come back from one cached row
    }

    public static TheoryData<string, string, string[]> Writes => new()
    {
        { "PUT", "series/1/monitored", ["series", "series/1"] },
        { "PUT", "series/1/quality-profile", ["series", "series/1"] },
        { "PUT", "series/edit", ["series", "series/1", "series/2"] }, // LIB-68
        { "PUT", "series/1/seasons/1/monitored", ["series", "series/1", "episodes/1", "calendar/x"] },
        { "PUT", "episodes/1/monitored", ["series", "series/1", "episodes/1", "calendar/x"] },
        { "PUT", "episodes/99/monitored", ["series", "series/1", "series/2", "episodes/1", "episodes/2", "calendar/x"] },
        { "DELETE", "episodes/1/file", ["series", "series/1", "episodes/1", "calendar/x"] },
        { "DELETE", "series/2", ["series", "series/2", "episodes/2", "discover", "calendar/x"] },
        { "POST", "series-discover/1/add", ["series", "discover", "calendar/x"] },
        { "POST", "series-lookup/500/add", ["series", "discover", "calendar/x"] },
        { "POST", "series-discover/1/ignore", ["discover"] },
        { "POST", "upgrades/1/ignore", ["series", "series/1", "episodes/1", "calendar/x"] },
        { "POST", "missing/1/ignore", ["series", "series/1", "episodes/1", "calendar/x"] },
    };

    [Theory, MemberData(nameof(Writes))] // CACHE-04: §6, Sonarr rows
    public async Task Each_sonarr_write_invalidates_exactly_what_it_touched(string method, string path, string[] invalid)
    {
        (await _http.PutAsJsonAsync("/api/settings/general", new { tmdb_api_key = Key })).EnsureSuccessStatusCode();
        var id = await Create();
        var instance = await Db().Instances.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(id));
        var cache = _app.Services.GetRequiredService<ArrCache>();
        foreach (var key in new[] { "series", "series/1", "series/2", "episodes/1", "episodes/2", "calendar/x", "discover", "other" })
            await cache.Get(instance, key, false, _ => Task.FromResult(0), CancellationToken.None);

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
