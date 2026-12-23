using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using RnHuntarr.Engine;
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
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "episode", EntityKey = "21", LastSearchedAt = DateTime.UtcNow, SearchCount = 3, FailedCount = 3 },
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "season", EntityKey = "22", LastSearchedAt = DateTime.UtcNow, SearchCount = 9 });
            await db.SaveChangesAsync();
        }

        var items = await List(id);

        Assert.Equal([(21, 3), (22, 0)], items.Select(i => (i!["id"]!.GetValue<int>(), i["searches"]!.GetValue<int>())));
        Assert.Equal([3, null], items.Select(i => i!["failing"]?.GetValue<int>())); // STATE-10
    }

    [Theory] // MISS-05: waits are 168 h, times 4 after a third search; hours from now, null: never searched
    [InlineData("episodes", 572, null)]
    [InlineData("season_packs", 158, 158)] // the season's own wait: episode 24, never searched, is due sooner
    [InlineData("shows", null, null)]      // the show itself was never searched
    public async Task Missing_items_say_when_the_hunt_may_search_them_next(string mode, int? searched, int? never)
    {
        var id = await Create("sonarr", "http://sonarr:8989");
        _app.Arr.Respond = (_, _) => Task.FromResult(Json(SonarrMissing.Replace("2999-01-01", "2020-01-03")));
        var now = DateTime.UtcNow;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Instances.Find(Guid.Parse(id))!.MissingMode = mode;
            db.SearchedEntities.AddRange(
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "episode", EntityKey = "21", LastSearchedAt = now.AddHours(-100), SearchCount = 3 },
                new SearchedEntity { InstanceId = Guid.Parse(id), EntityType = "season", EntityKey = "1_1", LastSearchedAt = now.AddHours(-10), SearchCount = 3 });
            await db.SaveChangesAsync();
        }

        var next = (await List(id)).ToDictionary(i => i!["id"]!.GetValue<int>(), i => i!["next_search"]?.GetValue<DateTime>().ToUniversalTime());

        int? Hours(int item) => next[item] is { } at ? (int)Math.Round((at - now).TotalHours) : null;
        Assert.Equal((searched, never), (Hours(21), Hours(22)));
    }

    [Fact] // STATE-09/10: the wait as a query and as a length are the same rule
    public void Searches_and_failures_make_the_wait_grow_alike()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal([1, 1, 1, 2, 4, 8, 8], Enumerable.Range(0, 7).Select(failed => (int)SearchWait.Of("movie", 0, failed, 24).TotalDays));
        foreach (var (type, searches, failed) in from t in new[] { "movie", "artist" } from s in Enumerable.Range(0, 6) from f in Enumerable.Range(0, 7) select (t, s, f))
        {
            bool Waits(TimeSpan ago) => SearchWait.Waiting(new[] { new SearchedEntity { EntityType = type, SearchCount = searches, FailedCount = failed, LastSearchedAt = now - ago } }
                .AsQueryable(), 24, now).Any();
            var wait = SearchWait.Of(type, searches, failed, 24);
            Assert.Equal((true, false), (Waits(wait - TimeSpan.FromSeconds(1)), Waits(wait)));
        }
    }

    [Fact] // MISS-05
    public void A_group_is_due_with_the_first_of_its_items()
    {
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        SearchedEntity Row(string type, string key, int searches) => new() { EntityType = type, EntityKey = key, SearchCount = searches, LastSearchedAt = at };
        UpgradeItem Album(int id, bool notReleased = false) => new(id, "", null, null, notReleased, Group: "artist:9");

        var next = SearchWait.Next([Row("artist", "9", 5), Row("album", "1", 5), Row("album", "2", 2)], [Album(1), Album(2), Album(3, true)], "album", 24);

        Assert.Equal(new() { [1] = at.AddHours(48), [2] = at.AddHours(48) }, next);
    }

    [Fact] // HUNT-29
    public async Task Items_the_tag_settings_leave_out_are_flagged()
    {
        var old = _app.Arr.Respond;
        _app.Arr.Respond = (path, ct) => path == "tag" ? Task.FromResult(Json("""[{"id": 6, "label": "west"}, {"id": 5, "label": "kids"}]"""))
            : path.StartsWith("wanted/missing") ? Task.FromResult(Json(SonarrMissing.Replace("\"monitored\": true, \"titleSlug\"", "\"monitored\": true, \"tags\": [5], \"titleSlug\"")))
            : old(path, ct);
        var id = await Create("sonarr", "http://sonarr:8989");
        var tags = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/tags"))!.AsArray();
        Assert.Equal([(5, "kids"), (6, "west")], tags.Select(t => (t!["id"]!.GetValue<int>(), t["label"]!.GetValue<string>())));

        async Task<HttpStatusCode> Save(object settings)
        {
            using var res = await _http.PutAsync($"/api/instances/{id}", System.Net.Http.Json.JsonContent.Create(settings));
            return res.StatusCode;
        }
        async Task<List<bool>> OffTag() => (await List(id)).Select(i => i!["off_tag"]!.GetValue<bool>()).ToList();

        Assert.Equal([false, false], await OffTag());
        Assert.Equal(HttpStatusCode.OK, await Save(new { skip_tag_id = 5 }));
        Assert.Equal([true, true], await OffTag());
        Assert.Equal(HttpStatusCode.BadRequest, await Save(new { only_tag_id = 5 })); // the same tag twice
        Assert.Equal(HttpStatusCode.OK, await Save(new { only_tag_id = 5, skip_tag_id = (int?)null }));
        Assert.Equal([false, false], await OffTag());
    }

    [Fact] // STATE-11
    public async Task An_item_can_be_skipped_and_searched_again()
    {
        var id = await Create("sonarr", "http://sonarr:8989");
        async Task<List<bool>> Skipped() => (await List(id)).Select(i => i!["skipped"]!.GetValue<bool>()).ToList();
        async Task<HttpStatusCode> Send(HttpMethod method, string instance)
        {
            using var res = await _http.SendAsync(new HttpRequestMessage(method, $"/api/instances/{instance}/hunt-skips/21"));
            return res.StatusCode;
        }

        foreach (var (method, skipped) in new[] { (HttpMethod.Put, true), (HttpMethod.Put, true), (HttpMethod.Delete, false), (HttpMethod.Delete, false) })
        {
            Assert.Equal(HttpStatusCode.NoContent, await Send(method, id));
            Assert.Equal([skipped, false], await Skipped());
        }
        Assert.Equal(HttpStatusCode.NotFound, await Send(HttpMethod.Put, Guid.NewGuid().ToString()));
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method != HttpMethod.Get); // it stays monitored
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
