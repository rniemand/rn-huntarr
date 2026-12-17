using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace RnHuntarr.Tests;

/// <summary>S28: §16 /api/openapi.json.</summary>
public sealed class OpenApiTests : IAsyncLifetime
{
    private readonly TestApp _app = new();

    public Task InitializeAsync() => Task.CompletedTask;


    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    [Fact]
    public async Task Describes_the_api_with_snake_case_names()
    {
        var doc = await _app.Api().GetFromJsonAsync<JsonElement>("/api/openapi.json");
        Assert.StartsWith("3.", doc.GetProperty("openapi").GetString());
        Assert.Equal("RnHuntarr API", doc.GetProperty("info").GetProperty("title").GetString());
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var path in new[] { "/api/status", "/api/settings/general", "/api/instances/{id}", "/api/history", "/api/schedules",
                     "/api/sabnzbd/instances", "/api/user/2fa/setup", "/api/auth/login", "/api/logs/stream" })
            Assert.Contains(path, paths);
        Assert.Contains("api_timeout", doc.GetProperty("components").GetProperty("schemas").GetProperty("GeneralSettings").GetProperty("properties")
            .EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Needs_a_session() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Api(signIn: false).GetAsync("/api/openapi.json")).StatusCode);
}
