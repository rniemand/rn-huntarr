using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>UPD-01</summary>
public sealed class NewVersionTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private Func<HttpResponseMessage> _commits = () => Status(HttpStatusCode.Forbidden); // the version alone is news too
    private Func<HttpResponseMessage> _hub = () => Tags("latest", "999.2.9", "999.2.10", "0.0.1");

    public NewVersionTests()
    {
        _app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));
        _http = _app.Api();
        _app.Arr.Respond = (_, _) => Task.FromResult(_app.Arr.Requests[^1].Url == NewVersion.Commits ? _commits() : _hub());
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static HttpResponseMessage Tags(params string[] names) => Json(new JsonObject
        { ["results"] = new JsonArray([.. names.Select(n => new JsonObject { ["name"] = n })]) }.ToJsonString());

    private int Calls => _app.Arr.Requests.Count(r => r.Url == NewVersion.Api);

    private async Task<string?> Ask() => JsonNode.Parse(await _http.GetStringAsync("/api/system/new-version"))!["version"]?.GetValue<string>();

    [Fact]
    public async Task The_highest_newer_version_is_told_and_asked_for_once_a_day()
    {
        Assert.Equal("999.2.10", await Ask());
        Assert.Equal("999.2.10", await Ask());
        Assert.Equal(1, Calls);

        _hub = () => Tags("latest", typeof(NewVersionTests).Assembly.GetName().Version!.ToString(3), "0.0.1"); // this very version
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Null(await Ask());
        Assert.Equal(2, Calls);
    }

    [Fact]
    public async Task What_is_new_comes_from_the_commits_between_the_two_versions()
    {
        static object Commit(string message) => new { commit = new { message } };
        var mine = typeof(NewVersion).Assembly.GetName().Version!.ToString(3);
        _commits = () => Json(System.Text.Json.JsonSerializer.Serialize(new[] { Commit("Not out yet"), Commit("v999.2.10\n\nmore"), Commit("Lists; passkeys (AUTH-09, MEDIA-47)\n\nmore"),
            Commit("Merge branch x"), Commit("v999.2.9"), Commit("v2ray is a word"), Commit($"v{mine}"), Commit("Had already") }));
        var news = JsonNode.Parse(await _http.GetStringAsync("/api/system/new-version"))!;
        Assert.Equal(["Lists", "Passkeys", "V2ray is a word"], news["changes"]!.AsArray().Select(c => (string)c!));
    }

    [Fact]
    public async Task A_failure_is_no_news_and_is_tried_again_an_hour_later()
    {
        _hub = () => Status(HttpStatusCode.TooManyRequests);
        Assert.Null(await Ask());
        _hub = () => Tags("999.0.0");
        Assert.Null(await Ask());
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal("999.0.0", await Ask());
    }

    [Fact]
    public async Task Turned_off_nothing_is_asked()
    {
        using var saved = await _http.PutAsJsonAsync("/api/settings/general", new { check_for_updates = false });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Null(await Ask());
        Assert.Equal(0, Calls);
    }
}
