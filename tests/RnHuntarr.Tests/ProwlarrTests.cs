using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class ProwlarrTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public ProwlarrTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "system/status" ? Json("""{"appName": "Prowlarr", "version": "1.30.2.4939"}""")
            : path == "indexer" ? Json("""[{"id": 1, "name": "NZBgeek", "enable": true}, {"id": 2, "name": "1337x", "enable": false}, {"id": 3, "name": "DrunkenSlug", "enable": true}]""")
            : Status(HttpStatusCode.NotFound));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<JsonObject> Put(object body)
    {
        var res = await _http.PutAsJsonAsync("/api/prowlarr/settings", body);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private async Task<JsonObject> Test(object body) =>
        (await (await _http.PostAsJsonAsync("/api/prowlarr/test-connection", body)).Content.ReadFromJsonAsync<JsonObject>())!;

    [Fact]
    public async Task Settings_save_without_returning_the_key_and_status_reads_the_version()
    {
        Assert.False((await _http.GetFromJsonAsync<JsonObject>("/api/prowlarr/status"))!["configured"]!.GetValue<bool>());

        var saved = await Put(new { api_url = "http://prowlarr:9696/", api_key = Key });
        Assert.Equal(("http://prowlarr:9696", true), (saved["api_url"]!.GetValue<string>(), saved["has_api_key"]!.GetValue<bool>()));
        Assert.DoesNotContain(Key, saved.ToJsonString());
        Assert.True((await Put(new { enabled = true }))["has_api_key"]!.GetValue<bool>()); // a partial save keeps the key

        var status = await _http.GetFromJsonAsync<JsonObject>("/api/prowlarr/status");
        Assert.Equal((true, "1.30.2.4939"), (status!["online"]!.GetValue<bool>(), status["version"]!.GetValue<string>()));
        Assert.Equal((3, 2), (status["indexers"]!.GetValue<int>(), status["enabled_indexers"]!.GetValue<int>()));
        var request = _app.Arr.Requests.Single(r => r.Url.EndsWith("/indexer"));
        Assert.Equal(("http://prowlarr:9696/api/v1/indexer", Key), (request.Url, request.ApiKey));
    }

    [Fact]
    public async Task Test_connection_reuses_the_saved_key_only_for_the_saved_url_and_rejects_other_apps()
    {
        await Put(new { api_url = "http://prowlarr:9696", api_key = Key });
        Assert.Equal("Connected to Prowlarr 1.30.2.4939.", (await Test(new { api_url = "http://prowlarr:9696" }))["message"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/prowlarr/test-connection", new { api_url = "http://evil:9696" })).StatusCode);

        _app.Arr.Respond = (_, _) => Task.FromResult(Json("""{"appName": "Sonarr", "version": "4.0.0"}"""));
        var wrong = await Test(new { api_url = "http://prowlarr:9696" });
        Assert.Equal((false, "This server is Sonarr, not Prowlarr."), (wrong["success"]!.GetValue<bool>(), wrong["message"]!.GetValue<string>()));
    }
}
