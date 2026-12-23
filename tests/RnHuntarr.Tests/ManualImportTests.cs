using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>HOME-13: importing a stuck download through the *arr's manual import (Sonarr v3 / Radarr v3 / Lidarr v1 shapes, trimmed).</summary>
public sealed class ManualImportTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Quality = """{"quality": {"id": 4, "name": "HDTV-720p", "source": "television"}, "revision": {"version": 2, "real": 0, "isRepack": true}}""";
    private static readonly string Listed = $$"""
        [{"id": 91, "path": "/dl/Pack/a.mkv", "relativePath": "a.mkv", "folderName": "Pack", "name": "a", "size": 900, "quality": {{Quality}},
          "languages": [{"id": 1, "name": "English"}], "releaseGroup": "GRP", "indexerFlags": 1, "releaseType": "singleEpisode", "episodes": [],
          "rejections": [{"reason": "Unknown Series", "type": "permanent"}]},
         {"id": 92, "path": "/dl/Pack/b.mkv", "relativePath": "b.mkv", "name": "b", "size": 5}]
        """;

    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _answers = new()
    {
        ["manualimport?downloadId=SAB%2F1&filterExistingFiles=false"] = Listed,
        ["qualitydefinition"] = """[{"id": 1, "quality": {"id": 4, "name": "HDTV-720p"}}, {"id": 2, "quality": {"id": 7, "name": "Bluray-1080p", "source": "bluray"}}]""",
        ["series/3"] = """{"id": 3, "title": "Right Show", "year": 2020}""",
        ["command"] = """{"id": 55}""",
        ["command/55"] = """{"id": 55, "status": "completed"}""",
    };
    private int _histories;
    private string[] _history = ["""{"records": []}"""];

    public ManualImportTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path.StartsWith("history?") ? (_history.Length == 0 ? Status(HttpStatusCode.InternalServerError) : Json(_history[Math.Min(_histories++, _history.Length - 1)]))
            : _answers.TryGetValue(path, out var json) ? Json(json) : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Create(string app)
    {
        using var res = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", new { api_url = $"http://{app}:8989", api_key = Key });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return $"/api/instances/{JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>()}/manual-import";
    }

    private async Task<(HttpStatusCode, JsonNode)> Post(string url, object body)
    {
        using var res = await _http.PostAsJsonAsync(url, body);
        return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
    }

    private JsonNode Sent(string to) => JsonNode.Parse(_app.Arr.Requests.Last(r => r.Method == HttpMethod.Post && r.Url.EndsWith(to)).Body!)!;

    private static void Same(string expected, JsonNode actual) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());

    [Fact]
    public async Task Lists_the_downloads_files_with_what_the_arr_makes_of_them()
    {
        var url = await Create("sonarr");
        var body = JsonNode.Parse(await _http.GetStringAsync($"{url}?download_id=SAB%2F1"))!;
        var file = body["files"]![0]!;
        Assert.Equal(("a.mkv", 900L, 4, "HDTV-720p"), ((string)file["name"]!, (long)file["size"]!, (int)file["quality_id"]!, (string)file["quality"]!));
        Assert.Null(file["item"]);
        Assert.Equal("Unknown Series", (string)file["reasons"]![0]!);
        Assert.Equal(["HDTV-720p", "Bluray-1080p"], body["qualities"]!.AsArray().Select(q => (string)q!["title"]!));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Another_show_is_matched_again_by_sonarr()
    {
        _answers["manualimport"] = """
            [{"id": 91, "path": "/dl/Pack/a.mkv", "seriesId": 3, "seasonNumber": 1, "episodes": [{"id": 31, "seasonNumber": 1, "episodeNumber": 2, "title": "Two"}], "episodeIds": null,
              "rejections": [{"reason": "Not an upgrade", "type": "permanent"}]}]
            """;
        var url = await Create("sonarr");
        var (status, rows) = await Post(url + "/match", new { download_id = "SAB/1", files = new[] { new { path = "/dl/Pack/a.mkv", item_id = 3 } } });
        Assert.Equal(HttpStatusCode.OK, status);
        var row = Assert.Single(rows.AsArray())!;
        Assert.Equal(("Right Show", 31, "Not an upgrade", "HDTV-720p", 900L),
            ((string)row["item"]!["title"]!, (int)row["episodes"]![0]!["id"]!, (string)row["reasons"]![0]!, (string)row["quality"]!, (long)row["size"]!));
        Same($$"""
            [{"path": "/dl/Pack/a.mkv", "downloadId": "SAB/1", "quality": {{Quality}}, "languages": [{"id": 1, "name": "English"}], "releaseGroup": "GRP",
              "indexerFlags": 1, "releaseType": "singleEpisode", "id": 91, "name": "a", "seriesId": 3, "episodeIds": []}]
            """, Sent("/manualimport"));
    }

    [Fact]
    public async Task Import_sends_the_files_with_the_choices_and_counts_what_the_history_says()
    {
        _history = ["""{"records": [{"id": 1, "eventType": "downloadFolderImported", "data": {"droppedPath": "/dl/Pack/b.mkv"}}]}""", """
            {"records": [{"id": 3, "eventType": "downloadFolderImported", "data": {"droppedPath": "/dl/Pack/a.mkv"}}, {"id": 2, "eventType": "grabbed", "data": {}},
                         {"id": 1, "eventType": "downloadFolderImported", "data": {"droppedPath": "/dl/Pack/b.mkv"}}]}
            """];
        var url = await Create("sonarr");
        var (status, result) = await Post(url, new
        {
            download_id = "SAB/1",
            files = new object[] { new { path = "/dl/Pack/a.mkv", item_id = 3, episode_ids = new[] { 31, 32 }, quality_id = 7 }, new { path = "/dl/Pack/b.mkv", item_id = 3, episode_ids = new[] { 33 } } },
        });
        Assert.Equal(HttpStatusCode.OK, status);
        Same("""{"imported": 1, "of": 2, "running": false}""", result); // b was imported before, not now
        Same("""
            {"name": "ManualImport", "importMode": "auto", "files": [
              {"path": "/dl/Pack/a.mkv", "downloadId": "SAB/1", "quality": {"quality": {"id": 7, "name": "Bluray-1080p", "source": "bluray"}, "revision": {"version": 2, "real": 0, "isRepack": true}},
               "languages": [{"id": 1, "name": "English"}], "releaseGroup": "GRP", "indexerFlags": 1, "releaseType": "singleEpisode", "folderName": "Pack", "seriesId": 3, "episodeIds": [31, 32]},
              {"path": "/dl/Pack/b.mkv", "downloadId": "SAB/1", "quality": {"quality": {"id": 0, "name": "Unknown"}, "revision": {"version": 1, "real": 0, "isRepack": false}},
               "languages": [{"id": 0, "name": "Unknown"}], "seriesId": 3, "episodeIds": [33]}]}
            """, Sent("/command"));
    }

    [Fact]
    public async Task Lidarr_keeps_the_albums_other_files()
    {
        _history = []; // unreadable
        var url = await Create("lidarr");
        var file = new { path = "/dl/Pack/a.mkv", item_id = 2, album_id = 20, album_release_id = 200, track_ids = new[] { 5 } };
        var (status, result) = await Post(url, new { download_id = "SAB/1", files = new[] { file } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(result["imported"]);
        var command = Sent("/command");
        Assert.False((bool)command["replaceExistingFiles"]!);
        Assert.Equal((2, 20, 200, 5), ((int)command["files"]![0]!["artistId"]!, (int)command["files"]![0]!["albumId"]!, (int)command["files"]![0]!["albumReleaseId"]!, (int)command["files"]![0]!["trackIds"]![0]!));
    }

    [Fact]
    public async Task Refuses_unknown_paths_and_unfinished_choices_and_reports_a_failed_command()
    {
        var url = await Create("radarr");
        async Task<HttpStatusCode> Try(object file) => (await Post(url, new { download_id = "SAB/1", files = new[] { file } })).Item1;
        Assert.Equal(HttpStatusCode.BadRequest, await Try(new { path = "/etc/passwd", item_id = 3 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Try(new { path = "/dl/Pack/a.mkv" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Try(new { path = "/dl/Pack/a.mkv", item_id = 3, quality_id = 99 }));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(url, new { download_id = "SAB/1" })).Item1);
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        _answers["command/55"] = """{"id": 55, "status": "failed"}""";
        Assert.Equal(HttpStatusCode.BadGateway, await Try(new { path = "/dl/Pack/a.mkv", item_id = 3 }));
    }
}
