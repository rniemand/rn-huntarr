using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class TestConnectionTests : IAsyncDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeArr _arr = new();
    private readonly FakeHttpClientFactory _clients;
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public TestConnectionTests()
    {
        _clients = new FakeHttpClientFactory(_arr);
        _app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<IHttpClientFactory>(_clients)));
        _http = _app.CreateClient();
        _arr.Respond = (path, _) => Task.FromResult(path == "system/status" ? Json(Fixture("sonarr/system-status.json")) : Status(HttpStatusCode.NotFound));
    }

    private async Task<(HttpStatusCode Status, JsonObject Body)> Test(object body)
    {
        using var res = await _http.PostAsJsonAsync("/api/instances/test-connection", body);
        return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject());
    }

    [Fact]
    public async Task Success_reports_version_and_uses_the_given_key()
    {
        var (status, body) = await Test(new { app = "sonarr", api_url = "http://sonarr:8989/", api_key = Key });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body["success"]!.GetValue<bool>());
        Assert.Equal("4.0.14.2939", body["version"]!.GetValue<string>());
        Assert.Equal("Connected to Sonarr 4.0.14.2939.", body["message"]!.GetValue<string>());
        var req = Assert.Single(_arr.Requests);
        Assert.Equal(("http://sonarr:8989/api/v3/system/status", Key), (req.Url, req.ApiKey));
        Assert.Equal(["arr"], _clients.Names);
    }

    [Fact]
    public async Task Wrong_app_fails()
    {
        var (_, body) = await Test(new { app = "radarr", api_url = "http://sonarr:8989", api_key = Key });
        Assert.False(body["success"]!.GetValue<bool>());
        Assert.Equal("This server is Sonarr, not Radarr.", body["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Failures_are_200_with_a_friendly_message()
    {
        _arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var (status, body) = await Test(new { app = "sonarr", api_url = "http://sonarr:8989", api_key = "wrong" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body["success"]!.GetValue<bool>());
        Assert.Equal("Unauthorized (401): the API key is wrong.", body["message"]!.GetValue<string>());
        Assert.Null(body["version"]);
    }

    [Theory]
    [InlineData("ftp://sonarr", "api_url")]
    [InlineData("file:///etc/passwd", "api_url")]
    [InlineData("sonarr:8989", "api_url")]
    [InlineData("", "api_url")]
    public async Task Only_http_and_https_are_probed(string url, string field)
    {
        var (status, body) = await Test(new { app = "sonarr", api_url = url, api_key = Key });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(field, body["errors"]!.AsObject().Select(e => e.Key));
        Assert.Empty(_arr.Requests);
    }

    [Fact]
    public async Task Unknown_app_and_missing_key_are_field_errors()
    {
        var (status, body) = await Test(new { app = "whisparr", api_url = "http://x" });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["api_key", "app"], body["errors"]!.AsObject().Select(e => e.Key).Order());
    }

    [Fact]
    public async Task Stored_key_is_reused_only_for_the_saved_url()
    {
        using var created = await _http.PostAsJsonAsync("/api/apps/sonarr/instances", new { api_url = "http://sonarr:8989", api_key = Key });
        var id = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();

        var (_, ok) = await Test(new { app = "sonarr", api_url = "http://SONARR:8989/", instance_id = id });
        Assert.True(ok["success"]!.GetValue<bool>());
        Assert.Equal(Key, _arr.Requests.Single().ApiKey);

        var (status, moved) = await Test(new { app = "sonarr", api_url = "http://elsewhere:8989", instance_id = id });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["api_key"], moved["errors"]!.AsObject().Select(e => e.Key));

        var (otherApp, _) = await Test(new { app = "radarr", api_url = "http://sonarr:8989", instance_id = id });
        Assert.Equal(HttpStatusCode.BadRequest, otherApp);
        Assert.Single(_arr.Requests);
    }

    [Fact]
    public async Task Ssl_verify_off_uses_the_unverified_client()
    {
        await _http.PutAsJsonAsync("/api/settings/general", new { ssl_verify = false });
        await Test(new { app = "sonarr", api_url = "https://sonarr", api_key = Key });
        Assert.Equal(["arr-no-ssl-verify"], _clients.Names);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }
}
