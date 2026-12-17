using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class ProfilarrTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;

    public ProfilarrTests()
    {
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "status" ? Json(Fixture("profilarr/status.json")) : Status(HttpStatusCode.NotFound));
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<JsonObject> Put(object body)
    {
        var res = await _http.PutAsJsonAsync("/api/profilarr/settings", body);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task Settings_save_without_returning_the_key_and_status_reads_the_version()
    {
        var unset = await _http.GetFromJsonAsync<JsonObject>("/api/profilarr/status");
        Assert.False(unset!["configured"]!.GetValue<bool>());

        var saved = await Put(new { api_url = "http://profilarr:6868/", api_key = Key });
        Assert.Equal("http://profilarr:6868", saved["api_url"]!.GetValue<string>());
        Assert.True(saved["has_api_key"]!.GetValue<bool>());
        Assert.DoesNotContain(Key, saved.ToJsonString());
        Assert.True((await Put(new { enabled = true }))["has_api_key"]!.GetValue<bool>()); // a partial save keeps the key

        var status = await _http.GetFromJsonAsync<JsonObject>("/api/profilarr/status");
        Assert.Equal((true, true, "2.0.0"), (status!["configured"]!.GetValue<bool>(), status["online"]!.GetValue<bool>(), status["version"]!.GetValue<string>()));
        var db = Assert.Single(status["databases"]!.AsArray())!;
        Assert.Equal(("Dictionarry", 3), (db["name"]!.GetValue<string>(), db["quality_profiles"]!.GetValue<int>()));
        var arr = Assert.Single(status["arrs"]!.AsArray())!;
        Assert.Equal(("Radarr", "radarr", 2, "idle"), (arr["name"]!.GetValue<string>(), arr["type"]!.GetValue<string>(),
            arr["quality_profiles"]!.GetValue<int>(), arr["sync_status"]!.GetValue<string>()));
        Assert.Equal(DateTimeOffset.Parse("2026-04-09T12:00:00Z"), arr["quality_profiles_synced_at"]!.GetValue<DateTimeOffset>());
        Assert.Equal((true, "idle"), (arr["delay_profiles"]!["configured"]!.GetValue<bool>(), arr["delay_profiles"]!["status"]!.GetValue<string>()));
        Assert.Null(arr["delay_profiles"]!["last_synced_at"]);
        Assert.False(arr["media_management"]!["configured"]!.GetValue<bool>());
        var request = _app.Arr.Requests.Last();
        Assert.Equal(("http://profilarr:6868/api/v1/status", Key), (request.Url, request.ApiKey));
    }

    [Fact]
    public async Task Test_connection_reuses_the_saved_key_only_for_the_saved_url_and_explains_a_bad_key()
    {
        await Put(new { api_url = "http://profilarr:6868", api_key = Key });
        var ok = await (await _http.PostAsJsonAsync("/api/profilarr/test-connection", new { api_url = "http://profilarr:6868" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("Connected to Profilarr 2.0.0.", ok!["message"]!.GetValue<string>());

        var other = await _http.PostAsJsonAsync("/api/profilarr/test-connection", new { api_url = "http://evil:6868" });
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);

        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var bad = await (await _http.PostAsJsonAsync("/api/profilarr/test-connection", new { api_url = "http://profilarr:6868" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.False(bad!["success"]!.GetValue<bool>());
        Assert.Contains("401", bad["message"]!.GetValue<string>());
    }
}
