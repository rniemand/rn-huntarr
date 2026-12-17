using System.Net;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>ALOG-01: an instance's own log, read through RnHuntarr.</summary>
public sealed class ArrLogTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Log = """
        {"page": 1, "pageSize": 100, "sortKey": "time", "sortDirection": "descending", "totalRecords": 3, "records": [
          {"id": 3, "time": "2026-12-10T19:00:03Z", "level": "error", "logger": "DownloadClient", "message": "Connection refused",
           "exception": "System.Net.Http.HttpRequestException: Connection refused", "exceptionType": "HttpRequestException"},
          {"id": 2, "time": "2026-12-10T19:00:02Z", "level": "info", "logger": "RssSyncService", "message": "RSS Sync Completed"},
          {"id": 1, "time": "2026-12-10T19:00:01Z", "level": "info", "logger": "RssSyncService", "message": "Starting RSS Sync"}
        ]}
        """;

    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public ArrLogTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path.StartsWith("log?") ? Json(Log) : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app, object body)
    {
        using var res = await _http.PostAsync($"/api/apps/{app}/instances", System.Net.Http.Json.JsonContent.Create(body));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Logs(string id, long? after = null)
    {
        using var res = await _http.GetAsync($"/api/instances/{id}/arr-logs{(after is null ? "" : $"?after={after}")}");
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 ? JsonNode.Parse(raw) : null);
    }

    [Theory]
    [InlineData("sonarr", "http://sonarr:8989/api/v3/log?")]
    [InlineData("lidarr", "http://lidarr:8686/api/v1/log?")]
    public async Task Returns_the_newest_entries_oldest_first(string app, string url)
    {
        var id = await Create(app, new { api_url = new Uri(url).GetLeftPart(UriPartial.Authority), api_key = Key });

        var (status, body) = await Logs(id);

        Assert.Equal(HttpStatusCode.OK, status);
        var entries = body!.AsArray();
        Assert.Equal([1L, 2L, 3L], entries.Select(e => e!["id"]!.GetValue<long>()));
        Assert.Equal(("error", "DownloadClient", "Connection refused"),
            (entries[2]!["level"]!.GetValue<string>(), entries[2]!["logger"]!.GetValue<string>(), entries[2]!["message"]!.GetValue<string>()));
        Assert.StartsWith("System.Net.Http.HttpRequestException", entries[2]!["exception"]!.GetValue<string>());
        Assert.Contains(_app.Arr.Requests, r => r.Url.StartsWith(url) && r.Url.Contains("sortDirection=descending") && r.ApiKey == Key);
    }

    [Fact]
    public async Task After_returns_only_newer_entries()
    {
        var id = await Create("radarr", new { api_url = "http://radarr:7878", api_key = Key });

        var (_, body) = await Logs(id, after: 2);

        Assert.Equal(3L, Assert.Single(body!.AsArray())!["id"]!.GetValue<long>());
    }

    [Fact]
    public async Task Missing_connection_unknown_instance_and_arr_errors_are_reported()
    {
        var bare = await Create("sonarr", new { });
        Assert.Equal(HttpStatusCode.Conflict, (await Logs(bare)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Logs(Guid.NewGuid().ToString())).Status);

        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });
        var (status, body) = await Logs(id);
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("401", body!["error"]!.GetValue<string>());
    }
}
