using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>IMPORT-01/02: an instance's import folder and the automatic import it triggers.</summary>
public sealed class ImportTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public ImportTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "command"
            ? Json("""{"id": 42, "name": "DownloadedEpisodesScan", "status": "queued"}""")
            : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<(HttpStatusCode Status, JsonObject Body)> Send(HttpMethod method, string url, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        using var res = await _http.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 && raw[0] == '{' ? JsonNode.Parse(raw)!.AsObject() : []);
    }

    private async Task<string> Create(string app, object body)
    {
        var (status, json) = await Send(HttpMethod.Post, $"/api/apps/{app}/instances", body);
        Assert.Equal(HttpStatusCode.Created, status);
        return json["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Import_posts_a_downloaded_episodes_scan_for_the_saved_folder()
    {
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key, import_path = "  /data/tv/  " });
        var status = await _http.GetFromJsonAsync<JsonArray>("/api/status");
        Assert.Equal("/data/tv/", status!.Single()!["import_path"]!.GetValue<string>());

        var (code, body) = await Send(HttpMethod.Post, $"/api/instances/{id}/import");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal(42, body["command_id"]!.GetValue<int>());
        var sent = Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.Equal("http://sonarr:8989/api/v3/command", sent.Url);
        Assert.Equal(Key, sent.ApiKey);
        var command = JsonNode.Parse(sent.Body!)!;
        Assert.Equal(("DownloadedEpisodesScan", "/data/tv/"), (command["name"]!.GetValue<string>(), command["path"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Import_without_a_folder_is_a_conflict_and_sends_nothing()
    {
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key, import_path = " " });

        var (code, body) = await Send(HttpMethod.Post, $"/api/instances/{id}/import");

        Assert.Equal(HttpStatusCode.Conflict, code);
        Assert.NotNull(body["error"]);
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Method == HttpMethod.Post);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, $"/api/instances/{Guid.NewGuid()}/import")).Status);
    }

    [Fact]
    public async Task Sonarr_errors_come_back_as_a_bad_gateway()
    {
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key, import_path = "/data/tv" });

        var (code, body) = await Send(HttpMethod.Post, $"/api/instances/{id}/import");

        Assert.Equal(HttpStatusCode.BadGateway, code);
        Assert.Contains("401", body["error"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("radarr", "DownloadedMoviesScan", "/data/movies/")]
    [InlineData("lidarr", "DownloadedAlbumsScan", "/data/music/")]
    public async Task Radarr_and_lidarr_get_their_own_scan_command(string app, string name, string folder)
    {
        var id = await Create(app, new { api_url = "http://arr:7878", api_key = Key, import_path = folder });

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/api/instances/{id}/import")).Status);

        var command = JsonNode.Parse(Assert.Single(_app.Arr.Requests, r => r.Method == HttpMethod.Post).Body!)!;
        Assert.Equal((name, folder), (command["name"]!.GetValue<string>(), command["path"]!.GetValue<string>()));
    }

    [Fact]
    public void Readarr_has_no_import_folder()
    {
        var instance = new Instance { App = ArrApp.Readarr, Name = "Books", ImportPath = "/data/books" };
        var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
        System.ComponentModel.DataAnnotations.Validator.TryValidateObject(instance, new(instance), results, true);
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(Instance.ImportPath)));
    }
}
