using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>UPG-01/02: the upgrade candidates of an instance, and unmonitoring one.</summary>
public sealed class UpgradeTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string SonarrCutoff = """
        {"page": 1, "pageSize": 1000, "totalRecords": 4, "records": [
          {"id": 11, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 2, "title": "Train", "airDateUtc": "2020-01-02T00:00:00Z", "monitored": true,
           "episodeFile": {"id": 7, "size": 1, "quality": {"quality": {"id": 4, "name": "HDTV-720p"}}},
           "series": {"id": 1, "title": "Firefly", "monitored": true, "titleSlug": "firefly"}},
          {"id": 12, "seriesId": 1, "seasonNumber": 1, "episodeNumber": 3, "title": "Future", "airDateUtc": "2999-01-01T00:00:00Z", "monitored": true,
           "series": {"id": 1, "title": "Firefly", "monitored": true, "titleSlug": "firefly"}},
          {"id": 13, "seriesId": 2, "seasonNumber": 1, "episodeNumber": 1, "title": "Off", "airDateUtc": "2020-01-02T00:00:00Z", "monitored": true,
           "series": {"id": 2, "title": "Angel", "monitored": false, "titleSlug": "angel"}},
          {"id": 14, "seriesId": 3, "seasonNumber": 2, "episodeNumber": 5, "title": null, "airDateUtc": "2020-01-02T00:00:00Z", "monitored": true,
           "series": {"id": 3, "title": "babylon 5", "monitored": true, "titleSlug": "babylon-5"}}
        ]}
        """;

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public UpgradeTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith("wanted/cutoff") ? Json(SonarrCutoff)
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

    [Fact]
    public async Task Lists_aired_monitored_cutoff_unmet_episodes_by_name_with_links()
    {
        var id = await Create("sonarr", "http://sonarr:8989");

        var items = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/upgrades"))!.AsArray();

        Assert.Equal(["babylon 5 - S02E05", "Firefly - S01E02 - Train"], items.Select(i => i!["name"]!.GetValue<string>()));
        Assert.Equal("http://sonarr:8989/series/firefly", items[1]!["link"]!.GetValue<string>());
        Assert.Equal(11, items[1]!["id"]!.GetValue<int>());
        Assert.Equal("HDTV-720p", items[1]!["quality"]!.GetValue<string>()); // UPG-04
        Assert.Null(items[0]!["quality"]);
        Assert.Contains(_app.Arr.Requests, r => r.Url.Contains("includeEpisodeFile=true"));
    }

    [Theory] // UPG-05: waits are 168 h, times 4 after a third search; hours from now
    [InlineData("episodes", 1, 572)]
    [InlineData("season_packs", 1, 572)] // the season was searched, but its only episode here isn't due before
    [InlineData("season_packs", 0, 572)]
    public async Task Items_say_how_often_and_when_next_the_upgrade_hunt_searches_them(string mode, int perCycle, int hours)
    {
        var id = await Create("sonarr", "http://sonarr:8989");
        var now = DateTime.UtcNow;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var instance = db.Instances.Find(Guid.Parse(id))!;
            (instance.MissingMode, instance.UpgradeMode, instance.UpgradeCount) = ("shows", mode, perCycle);
            db.SearchedEntities.AddRange(
                new SearchedEntity { InstanceId = instance.Id, EntityType = "episode", EntityKey = "11", LastSearchedAt = now.AddHours(-100), SearchCount = 3 },
                new SearchedEntity { InstanceId = instance.Id, EntityType = "season", EntityKey = "3_2", LastSearchedAt = now.AddHours(-10), SearchCount = 1 });
            await db.SaveChangesAsync();
        }

        var items = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/upgrades"))!.AsArray().ToDictionary(i => i!["id"]!.GetValue<int>(), i => i!);

        int? Hours(int item) => items[item]["next_search"] is { } at ? (int)Math.Round((at.GetValue<DateTime>().ToUniversalTime() - now).TotalHours) : null;
        Assert.Equal((3, 0), (items[11]["searches"]!.GetValue<int>(), items[14]["searches"]!.GetValue<int>()));
        Assert.Equal((hours, mode == "season_packs" ? 158 : null), (Hours(11), Hours(14))); // 14: only its season was searched
        Assert.All(items.Values, i => Assert.Equal(perCycle == 0, i["hunt_off"]!.GetValue<bool>()));
    }

    [Theory]
    [InlineData("sonarr", "http://sonarr:8989", "episode/monitor", """{"episodeIds":[42],"monitored":false}""")]
    [InlineData("radarr", "http://radarr:7878", "movie/editor", """{"movieIds":[42],"monitored":false}""")]
    [InlineData("lidarr", "http://lidarr:8686", "album/monitor", """{"albumIds":[42],"monitored":false}""")]
    public async Task Ignore_unmonitors_the_item(string app, string url, string path, string body)
    {
        var id = await Create(app, url);

        using var res = await _http.PostAsync($"/api/instances/{id}/upgrades/42/ignore", null);

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var put = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Put);
        Assert.EndsWith(path, put.Url);
        Assert.Equal(body, put.Body);
    }

    [Fact] // UPG-04
    public async Task Radarr_upgrades_carry_the_quality_of_the_file_on_disk()
    {
        var id = await Create("radarr", "http://radarr:7878");
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("wanted/cutoff") ? Json("""
            {"page": 1, "pageSize": 1000, "totalRecords": 2, "records": [
              {"id": 5, "title": "Alien", "year": 1979, "monitored": true, "hasFile": true, "qualityProfileId": 1,
               "movieFile": {"quality": {"quality": {"id": 7, "name": "Bluray-1080p"}}}},
              {"id": 6, "title": "Heat", "year": 1995, "monitored": true, "hasFile": true, "qualityProfileId": 1}
            ]}
            """) : Status(HttpStatusCode.NotFound));

        var items = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/upgrades"))!.AsArray();

        Assert.Equal("Bluray-1080p", items.Single(i => i!["id"]!.GetValue<int>() == 5)!["quality"]!.GetValue<string>());
        Assert.Null(items.Single(i => i!["id"]!.GetValue<int>() == 6)!["quality"]);
    }

    [Fact]
    public async Task Arr_errors_and_unknown_instances_are_reported()
    {
        var id = await Create("radarr", "http://radarr:7878");
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));

        using var list = await _http.GetAsync($"/api/instances/{id}/upgrades");
        using var ignore = await _http.PostAsync($"/api/instances/{id}/upgrades/1/ignore", null);
        using var unknown = await _http.GetAsync($"/api/instances/{Guid.NewGuid()}/upgrades");

        Assert.Equal(HttpStatusCode.BadGateway, list.StatusCode);
        Assert.Contains("401", await list.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadGateway, ignore.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
}
