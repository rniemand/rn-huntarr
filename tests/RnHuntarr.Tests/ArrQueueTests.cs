using System.Net;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>QUEUE-01: an instance's download queue, read through RnHuntarr, with why an item is stuck.</summary>
public sealed class ArrQueueTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Blocked = """
        {"id": 7, "title": "Example.Show.S01E03.1080p.WEB.h264-GROUP", "size": 2000, "sizeleft": 0, "timeleft": "00:00:00",
         "status": "completed", "trackedDownloadStatus": "warning", "trackedDownloadState": "importBlocked",
         "statusMessages": [{"title": "Example.Show.S01E03.1080p.WEB.h264-GROUP", "messages": ["No files found are eligible for import"]},
                            {"title": "sample.mkv", "messages": ["Sample"]}],
         "protocol": "usenet", "downloadClient": "SABnzbd"}
        """;
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private string _queue = $$"""{"page": 1, "pageSize": 50, "totalRecords": 3, "records": [{{Blocked}}]}""";

    public ArrQueueTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("queue?") ? Json(_queue) : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app, object body)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", System.Net.Http.Json.JsonContent.Create(body));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Queue(string id)
    {
        using var res = await _http.GetAsync($"/api/instances/{id}/arr-queue");
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 ? JsonNode.Parse(raw) : null);
    }

    [Fact]
    public async Task Lists_the_queue_with_the_reasons_an_item_is_stuck()
    {
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });

        var (status, body) = await Queue(id);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, body!["total"]!.GetValue<int>());
        var item = Assert.Single(body["items"]!.AsArray())!;
        Assert.Equal((7, "importBlocked", "warning", "SABnzbd", 2000L, 0L),
            (item["id"]!.GetValue<int>(), item["state"]!.GetValue<string>(), item["tracked_status"]!.GetValue<string>(),
             item["download_client"]!.GetValue<string>(), item["size"]!.GetValue<long>(), item["size_left"]!.GetValue<long>()));
        // The release's own title isn't repeated before its message; another file's name is.
        Assert.Equal(["No files found are eligible for import", "sample.mkv: Sample"], item["messages"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.Contains(_app.Arr.Requests, r => r.Url.StartsWith("http://sonarr:8989/api/v3/queue?page=1&pageSize=1000") && r.ApiKey == Key);
    }

    [Theory] // HOME-20
    [InlineData("sonarr", "\"seriesId\": 5, \"seasonNumber\": 0, \"episodeId\": 9", 5, 0, 9)]
    [InlineData("radarr", "\"movieId\": 6", 6, null)]
    [InlineData("lidarr", "\"artistId\": 7, \"albumId\": 8", 7, 8)]
    [InlineData("sonarr", "\"title\": \"x\"", null, null)] // not matched
    public async Task Says_what_an_item_is_for(string app, string fields, int? media, int? part, int? episode = null)
    {
        _queue = $$"""{"page": 1, "totalRecords": 1, "records": [{"id": 7, {{fields}}}]}""";
        var (_, body) = await Queue(await Create(app, new { api_url = $"http://{app}:1", api_key = Key }));
        var item = Assert.Single(body!["items"]!.AsArray())!;
        Assert.Equal((media, part, episode, media is not null), ((int?)item["media_id"], (int?)item["part_id"], (int?)item["episode_id"], (bool)item["known"]!));
    }

    [Fact]
    public async Task Reads_the_v1_list_shape()
    {
        _queue = $"[{Blocked}]";
        var id = await Create("lidarr", new { api_url = "http://lidarr:8686", api_key = Key });

        var (_, body) = await Queue(id);

        Assert.Equal(1, body!["total"]!.GetValue<int>());
        Assert.Single(body["items"]!.AsArray());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NoContent)] // already gone
    [InlineData(HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway)]
    public async Task Deletes_an_item_from_the_queue_and_its_client(HttpStatusCode answer, HttpStatusCode expected)
    {
        var id = await Create("lidarr", new { api_url = "http://lidarr:8686", api_key = Key });
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(answer));

        using var res = await _http.DeleteAsync($"/api/instances/{id}/arr-queue/7");

        Assert.Equal(expected, res.StatusCode);
        Assert.Contains(_app.Arr.Requests, r => r.Method == HttpMethod.Delete
            && r.Url == "http://lidarr:8686/api/v1/queue/7?removeFromClient=true&blocklist=false");
    }

    [Theory] // HOME-12
    [InlineData("?block=true", "true", null, null)]
    [InlineData("?block=true&search=true", "false", """{"autoRedownloadFailed": true, "autoRedownloadFailedFromInteractiveSearch": true}""", "yes")]
    [InlineData("?block=true&search=true", "false", """{"autoRedownloadFailed": true}""", "yes")]
    [InlineData("?block=true&search=true", "false", """{"autoRedownloadFailed": true, "autoRedownloadFailedFromInteractiveSearch": false}""", "unless_picked")]
    [InlineData("?block=true&search=true", "false", """{"autoRedownloadFailed": false, "autoRedownloadFailedFromInteractiveSearch": true}""", "no")]
    [InlineData("?block=true&search=true", "false", null, "unknown")] // its settings can't be read
    public async Task Blocks_the_release_and_says_whether_another_is_searched_for(string query, string skip, string? config, string? search)
    {
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("queue/7") ? Status(HttpStatusCode.OK)
            : path == "config/downloadclient" && config is not null ? Json(config) : Status(HttpStatusCode.NotFound));

        using var res = await _http.DeleteAsync($"/api/instances/{id}/arr-queue/7{query}");

        Assert.Equal(search is null ? HttpStatusCode.NoContent : HttpStatusCode.OK, res.StatusCode);
        if (search is not null) Assert.Equal(search, (string)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["search"]!);
        Assert.Contains(_app.Arr.Requests, r => r.Method == HttpMethod.Delete
            && r.Url == $"http://sonarr:8989/api/v3/queue/7?removeFromClient=true&blocklist=true&skipRedownload={skip}");
    }

    [Fact] // HOME-12
    public async Task An_item_that_already_left_the_queue_is_not_reported_as_blocked()
    {
        var id = await Create("radarr", new { api_url = "http://radarr:7878", api_key = Key });
        using var res = await _http.DeleteAsync($"/api/instances/{id}/arr-queue/7?block=true");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task Missing_connection_unknown_instance_and_arr_errors_are_reported()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await Queue(await Create("sonarr", new { }))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Queue(Guid.NewGuid().ToString())).Status);

        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var (status, body) = await Queue(await Create("radarr", new { api_url = "http://radarr:7878", api_key = Key }));
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("401", body!["error"]!.GetValue<string>());
    }

    [Theory] // HOME-28
    [InlineData("sonarr", "v3", "\"series\": {\"title\": \"Lost\"}", "Lost")]
    [InlineData("radarr", "v3", "\"movie\": {\"title\": \"Dune\"}", "Dune")]
    [InlineData("lidarr", "v1", "\"artist\": {\"artistName\": \"Portishead\"}", "Portishead")]
    [InlineData("sonarr", "v3", "\"message\": null", null)] // its show is gone
    public async Task Blocked_releases_are_listed_and_unblocked(string app, string version, string fields, string? media)
    {
        var id = await Create(app, new { api_url = $"http://{app}:1", api_key = Key });
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("blocklist?") ? Json($$"""{"totalRecords": 21, "records": [{"id": 4, "sourceTitle": "A.Release", "date": "2026-12-30T10:00:00Z", "indexer": "geek", {{fields}}}]}""")
            : path == "blocklist/4" ? Status(HttpStatusCode.OK) : Status(HttpStatusCode.NotFound));

        var list = JsonNode.Parse(await _http.GetStringAsync($"/api/instances/{id}/blocklist?page=2"))!;
        Assert.Equal((21, 4, "A.Release", media), ((int)list["total"]!, (int)list["items"]![0]!["id"]!, (string)list["items"]![0]!["title"]!, (string?)list["items"]![0]!["for"]));
        Assert.Contains(_app.Arr.Requests, r => r.Url == $"http://{app}:1/api/{version}/blocklist?page=2&pageSize=20&sortKey=date&sortDirection=descending");

        foreach (var item in new[] { 4, 5 }) // 5 was unblocked already
        {
            using var res = await _http.DeleteAsync($"/api/instances/{id}/blocklist/{item}");
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }
        Assert.Contains(_app.Arr.Requests, r => r.Method == HttpMethod.Delete && r.Url == $"http://{app}:1/api/{version}/blocklist/4");
    }
}
