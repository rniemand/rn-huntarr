using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>MISS-01/02: the missing candidates of an instance, and unmonitoring one.</summary>
public sealed class MissingTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string SonarrMissing = """
        {"page": 1, "pageSize": 1000, "totalRecords": 3, "records": [
          {"id": 21, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 4, "title": "Shindig", "airDateUtc": "2020-01-02T00:00:00Z", "monitored": true,
           "series": {"id": 1, "title": "Firefly", "monitored": true, "titleSlug": "firefly"}},
          {"id": 22, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 5, "title": "Future", "airDateUtc": "2999-01-01T00:00:00Z", "monitored": true,
           "series": {"id": 1, "title": "Firefly", "monitored": true, "titleSlug": "firefly"}},
          {"id": 23, "seriesId": 2, "seasonNumber": 1, "episodeNumber": 1, "title": "Off", "airDateUtc": "2020-01-02T00:00:00Z", "monitored": true,
           "series": {"id": 2, "title": "Angel", "monitored": false, "titleSlug": "angel"}}
        ]}
        """;

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public MissingTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith("wanted/missing") && _app.Arr.Requests[^1].Url.Contains("sonarr") ? Json(SonarrMissing)
            : path.StartsWith("wanted/missing") && _app.Arr.Requests[^1].Url.Contains("radarr") ? Json(Fixture("radarr/wanted-missing.json"))
            : path.StartsWith("wanted/missing") ? Json(Fixture("lidarr/wanted-missing.json"))
            : path is "episode/monitor" or "movie/editor" or "album/monitor" ? Status(HttpStatusCode.Accepted)
            : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app, string url)
    {
        // Disabled, so no hunt cycle talks to the fake while the test runs.
        using var res = await _http.PostAsync($"/api/apps/{app}/instances",
            System.Net.Http.Json.JsonContent.Create(new { api_url = url, api_key = Key, enabled = false }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<JsonArray> List(string id) => JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/missing"))!.AsArray();

    [Fact]
    public async Task Sonarr_lists_monitored_missing_episodes_with_links_flagging_unaired_ones()
    {
        var items = await List(await Create("sonarr", "http://sonarr:8989"));

        // All monitored missing episodes, as Sonarr counts them; the unaired one is flagged (the hunt skips it, skip_future).
        Assert.Equal([(21, false), (22, true)], items.Select(i => (i!["id"]!.GetValue<int>(), i["not_released"]!.GetValue<bool>())));
        Assert.Equal((21, "Firefly - S01E04 - Shindig", "http://sonarr:8989/series/firefly"),
            (items[0]!["id"]!.GetValue<int>(), items[0]!["name"]!.GetValue<string>(), items[0]!["link"]!.GetValue<string>()));
    }

    [Fact] // MISS-03
    public async Task Missing_items_carry_how_often_the_hunt_searched_them()
    {
        var id = await Create("sonarr", "http://sonarr:8989");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.SearchedEntities.AddRange(
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "episode", EntityKey = "21", LastSearchedAt = DateTime.UtcNow, SearchCount = 3 },
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "season", EntityKey = "22", LastSearchedAt = DateTime.UtcNow, SearchCount = 9 });
            await db.SaveChangesAsync();
        }

        var items = await List(id);

        Assert.Equal([(21, 3), (22, 0)], items.Select(i => (i!["id"]!.GetValue<int>(), i["searches"]!.GetValue<int>())));
    }

    [Theory]
    [InlineData("radarr", "http://radarr:7878", new[] { 2, 3 })]
    [InlineData("lidarr", "http://lidarr:8686", new[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
    public async Task Radarr_and_lidarr_list_their_wanted_missing_items(string app, string url, int[] ids)
    {
        var items = await List(await Create(app, url));

        Assert.Equal(ids, items.Select(i => i!["id"]!.GetValue<int>()).Order());
        Assert.Contains(items, i => i!["link"] is not null); // fixture items without a slug have no link
        Assert.All(items.Where(i => i!["link"] is not null), i => Assert.StartsWith(url + "/", i!["link"]!.GetValue<string>()));
        if (app == "lidarr") // LIB-39: downloaded / total tracks, where Lidarr counted any
            Assert.Equal(["3 / 10"], items.Select(i => i!["tracks"]?.GetValue<string>()).OfType<string>());
    }

    [Fact]
    public async Task Ignore_unmonitors_the_item()
    {
        var id = await Create("radarr", "http://radarr:7878");

        using var res = await _http.PostAsync($"/api/instances/{id}/missing/42/ignore", null);

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.EndsWith("movie/editor", put.Url);
        Assert.Equal("""{"movieIds":[42],"monitored":false}""", put.Body);
    }
}
