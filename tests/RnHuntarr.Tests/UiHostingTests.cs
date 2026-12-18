using System.Net;

namespace RnHuntarr.Tests;

/// <summary>S13: the built UI is served from wwwroot; pages fall back to index.html; assets are public.</summary>
public sealed class UiHostingTests : IAsyncLifetime
{
    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "rn-huntarr-tests", "web-" + Guid.NewGuid().ToString("N"));
    private readonly TestApp _app;

    public UiHostingTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>ui-hosting-fixture</title>");
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-abc123.js"), "console.log(1)");
        _app = new TestApp(settings: new() { ["webroot"] = _webRoot });
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/setup")]
    public async Task Open_pages_serve_the_app_without_a_session(string path)
    {
        var response = await _app.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("<title>ui-hosting-fixture</title>", await response.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", response.Headers.CacheControl!.ToString());
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Other_pages_serve_the_app_once_signed_in()
    {
        var response = await _app.Api().GetAsync("/apps/sonarr");
        Assert.Contains("<title>ui-hosting-fixture</title>", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Api().GetAsync("/api/nope")).StatusCode); // unknown API stays 404
    }

    [Fact]
    public async Task Assets_are_public_and_cached()
    {
        var response = await _app.CreateClient().GetAsync("/assets/index-abc123.js");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact] // UI-54
    public async Task Assets_are_compressed_and_api_answers_are_not()
    {
        async Task<HttpResponseMessage> Get(HttpClient client, string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "Accept-Encoding", "gzip" } } };
            return await client.SendAsync(request);
        }
        using var asset = await Get(_app.CreateClient(), "/assets/index-abc123.js");
        Assert.Equal(["gzip"], asset.Content.Headers.ContentEncoding);
        Assert.Contains("immutable", asset.Headers.CacheControl!.ToString());
        using var api = await Get(_app.Api(), "/api/settings/general");
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Empty(api.Content.Headers.ContentEncoding);
    }

    /// <summary>SEC-06: the UI never renders server or user data as HTML.</summary>
    [Fact]
    public void Ui_source_has_no_raw_html_rendering()
    {
        var dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "ui", "src"))) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException("ui/src");
        var offenders = Directory.EnumerateFiles(Path.Combine(dir, "ui", "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".svelte") || f.EndsWith(".ts"))
            .Where(f => File.ReadAllText(f) is var text && (text.Contains("{@html") || text.Contains("innerHTML") || text.Contains("insertAdjacentHTML")))
            .ToList();
        Assert.Empty(offenders);
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_webRoot, recursive: true);
    }
}
