using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Health;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>HEALTH-01..03, 09, 10: the health monitor asks each app for its problems and reports changes.</summary>
public sealed class HealthTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private string _health = "[]";
    private string _warnings = """{"warnings": []}""";
    private readonly List<HealthChange> _changes = [];

    public HealthTests()
    {
        _app = new TestApp(clock: _clock);
        _http = _app.Api();
        _app.Arr.Respond = (path, _) => Task.FromResult(
            path == "health" ? _health == "down" ? Status(HttpStatusCode.ServiceUnavailable) : Json(_health)
            : path.Contains("mode=warnings") ? Json(_warnings)
            : Json("{}"));
        _app.Services.GetRequiredService<HealthChanged>().Changed += _changes.Add;
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<string> Sonarr()
    {
        using var res = await _http.PostAsync("/api/apps/sonarr/instances", JsonContent.Create(new { name = "TV", api_url = "http://sonarr:8989", api_key = Key }));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }

    private async Task<JsonArray> Check()
    {
        using var res = await _http.PostAsync("/api/health/check", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray();
    }

    private int HealthCalls() => _app.Arr.Requests.Count(r => r.Url.EndsWith("/health") || r.Url.Contains("mode=warnings"));

    [Fact]
    public async Task An_arrs_issues_are_listed_worst_first_without_ok_entries()
    {
        var id = await Sonarr();
        _health = """
            [{"source": "UpdateCheck", "type": "notice", "message": "New update is available", "wikiUrl": "https://wiki.servarr.com/sonarr/system#updates"},
             {"source": "IndexerStatusCheck", "type": "warning", "message": "Indexers unavailable due to failures: NZBgeek", "wikiUrl": "javascript:alert(1)"},
             {"source": "RootFolderCheck", "type": "error", "message": "Missing root folder: /tv"},
             {"source": "DownloadClientCheck", "type": "ok", "message": ""}]
            """;

        var sonarr = (await Check()).Single()!;

        Assert.Equal(id, sonarr["instance_id"]!.GetValue<string>());
        Assert.Equal(("sonarr", "TV", true, 0), (sonarr["app"]!.GetValue<string>(), sonarr["name"]!.GetValue<string>(),
            sonarr["online"]!.GetValue<bool>(), sonarr["hidden"]!.GetValue<int>()));
        Assert.Equal("http://sonarr:8989", sonarr["url"]!.GetValue<string>());
        // HEALTH-06: notices only with the setting on
        Assert.Equal(["error", "warning"], sonarr["issues"]!.AsArray().Select(i => i!["level"]!.GetValue<string>()));
        using (var on = await _http.PutAsync("/api/settings/general", JsonContent.Create(new { health_notices = true })))
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        var issues = JsonSerializer.Deserialize<JsonArray>(await _http.GetStringAsync("/api/health"))!.Single()!["issues"]!.AsArray();
        Assert.Equal(["error", "warning", "notice"], issues.Select(i => i!["level"]!.GetValue<string>()));
        Assert.Equal("Missing root folder: /tv", issues[0]!["message"]!.GetValue<string>());
        Assert.Null(issues[1]!["link"]); // only http(s) links
        Assert.Equal("https://wiki.servarr.com/sonarr/system#updates", issues[2]!["link"]!.GetValue<string>());
        Assert.Contains(_app.Arr.Requests, r => r.Url == "http://sonarr:8989/api/v3/health");
    }

    [Fact]
    public async Task Prowlarr_and_SABnzbd_are_checked_too_in_both_warning_shapes()
    {
        using (var p = await _http.PutAsync("/api/prowlarr/settings", JsonContent.Create(new { api_url = "http://prowlarr:9696", api_key = Key })))
            Assert.Equal(HttpStatusCode.OK, p.StatusCode);
        using (var s = await _http.PostAsync("/api/sabnzbd/instances", JsonContent.Create(new { api_url = "http://sab:8080", api_key = Key })))
            Assert.Equal(HttpStatusCode.Created, s.StatusCode);
        _health = """[{"source": "IndexerStatusCheck", "type": "error", "message": "All indexers are unavailable"}]""";
        _warnings = """{"warnings": [{"text": "Disk full", "type": "ERROR", "time": 1}, {"text": "Server timed out", "type": "WARNING", "time": 2}]}""";

        var all = await Check();
        var prowlarr = all.Single(h => h!["app"]!.GetValue<string>() == "prowlarr")!;
        var sab = all.Single(h => h!["app"]!.GetValue<string>() == "sabnzbd")!;
        Assert.Equal(HealthMonitor.ProwlarrId.ToString(), prowlarr["instance_id"]!.GetValue<string>());
        Assert.Equal("All indexers are unavailable", prowlarr["issues"]![0]!["message"]!.GetValue<string>());
        Assert.Equal([("error", "Disk full"), ("warning", "Server timed out")],
            sab["issues"]!.AsArray().Select(i => (i!["level"]!.GetValue<string>(), i["message"]!.GetValue<string>())));

        _warnings = """{"warnings": ["Old style warning"]}""";
        _clock.Advance(HealthMonitor.CheckNowEvery);
        sab = (await Check()).Single(h => h!["app"]!.GetValue<string>() == "sabnzbd")!;
        Assert.Equal("Old style warning", sab["issues"]![0]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Check_now_asks_at_most_every_30_seconds()
    {
        await Sonarr();
        await Check();
        var calls = HealthCalls();
        await Check();
        Assert.Equal(calls, HealthCalls());
        _clock.Advance(HealthMonitor.CheckNowEvery);
        await Check();
        Assert.Equal(calls + 1, HealthCalls());
    }

    [Fact] // HEALTH-09, HEALTH-10
    public async Task Changes_are_published_but_not_the_first_result_and_an_outage_clears_nothing()
    {
        await Sonarr();
        _health = """[{"source": "A", "type": "warning", "message": "One"}]""";
        await Check();
        Assert.Empty(_changes); // the first result after start-up

        _health = """[{"source": "B", "type": "error", "message": "Two"}]""";
        _clock.Advance(HealthMonitor.CheckNowEvery);
        await Check();
        var change = Assert.Single(_changes);
        Assert.Equal(("Two", "One", (bool?)null), (change.Appeared.Single().Message, change.Cleared.Single().Message, change.Online));

        _health = "down";
        _clock.Advance(HealthMonitor.CheckNowEvery);
        var down = (await Check()).Single()!;
        Assert.False(down["online"]!.GetValue<bool>());
        Assert.Equal("Sonarr returned a server error (503).", down["error"]!.GetValue<string>());
        Assert.Empty(down["issues"]!.AsArray());
        Assert.Equal((false, 0, 0), (_changes[1].Online, _changes[1].Appeared.Count, _changes[1].Cleared.Count));

        _clock.Advance(HealthMonitor.CheckNowEvery);
        await Check(); // still down: no new change
        Assert.Equal(2, _changes.Count);

        _clock.Advance(HealthMonitor.CheckNowEvery);
        _health = """[{"source": "B", "type": "error", "message": "Two"}]""";
        await Check();
        Assert.Equal((true, 0, 0), (_changes[2].Online, _changes[2].Appeared.Count, _changes[2].Cleared.Count)); // the same issue as before the outage
    }

    [Fact] // HEALTH-01: in the real app the loop checks at start-up and again when an instance is added
    public async Task The_background_loop_checks_new_instances_at_once()
    {
        await using var app = new TestApp(settings: new() { ["HEALTH_BACKGROUND"] = "true" });
        app.Arr.Respond = (path, _) => Task.FromResult(Json(path == "health" ? """[{"source": "A", "type": "error", "message": "Broken"}]""" : "{}"));
        var http = app.Api();
        using (await http.PostAsync("/api/apps/sonarr/instances", JsonContent.Create(new { api_url = "http://sonarr:8989", api_key = Key }))) { }

        JsonArray health = [];
        for (var i = 0; i < 50 && health.Count == 0; i++)
        {
            await Task.Delay(100);
            health = JsonSerializer.Deserialize<JsonArray>(await http.GetStringAsync("/api/health"))!;
        }
        Assert.Equal("Broken", health.Single()!["issues"]![0]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Paused_instances_are_checked_disabled_and_deleted_ones_are_not()
    {
        var id = await Sonarr();
        using (await _http.PostAsync($"/api/instances/{id}/pause", null)) { }
        Assert.Single(await Check());

        using (await _http.PutAsync($"/api/instances/{id}", JsonContent.Create(new { enabled = false }))) { }
        _clock.Advance(HealthMonitor.CheckNowEvery);
        Assert.Empty(await Check());
        Assert.Empty(JsonSerializer.Deserialize<JsonArray>(await _http.GetStringAsync("/api/health"))!);
    }

    [Fact] // HEALTH-07
    public async Task Hidden_issues_are_set_aside_until_they_go_away_and_come_back_and_go_with_their_instance()
    {
        const string issue = """[{"source": "IndexerStatusCheck", "type": "warning", "message": "Indexers unavailable: NZBgeek"}]""";
        _health = issue;
        var id = await Sonarr();
        await Check();
        var hide = new { instance_id = id, source = "IndexerStatusCheck", message = "Indexers unavailable: NZBgeek" };
        using (var res = await _http.PostAsJsonAsync("/api/health/hide", hide)) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        using (await _http.PostAsJsonAsync("/api/health/hide", hide)) { } // twice is fine
        var h = JsonSerializer.Deserialize<JsonArray>(await _http.GetStringAsync("/api/health"))!.Single()!;
        Assert.Empty(h["issues"]!.AsArray());
        Assert.Equal(1, h["hidden"]!.GetValue<int>());
        Assert.Equal("Indexers unavailable: NZBgeek", h["hidden_issues"]![0]!["message"]!.GetValue<string>());

        // a different indexer named is a new issue
        _health = issue.Replace("NZBgeek", "DrunkenSlug");
        _clock.Advance(HealthMonitor.CheckNowEvery);
        Assert.Single((await Check()).Single()!["issues"]!.AsArray());
        // the hidden one went away, so when it comes back it shows
        _health = issue;
        _clock.Advance(HealthMonitor.CheckNowEvery);
        Assert.Equal(0, (await Check()).Single()!["hidden"]!.GetValue<int>());

        // show again
        using (await _http.PostAsJsonAsync("/api/health/hide", hide)) { }
        using (var req = new HttpRequestMessage(HttpMethod.Delete, "/api/health/hide") { Content = JsonContent.Create(hide) })
        using (var res = await _http.SendAsync(req)) Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Single(JsonSerializer.Deserialize<JsonArray>(await _http.GetStringAsync("/api/health"))!.Single()!["issues"]!.AsArray());

        // the instance's rows go with it (daily prune)
        using (await _http.PostAsJsonAsync("/api/health/hide", hide)) { }
        using (await _http.DeleteAsync($"/api/instances/{id}")) { }
        using var scope = _app.Services.CreateScope();
        Assert.Equal(1, await HealthMonitor.PruneHidden(scope.ServiceProvider.GetRequiredService<RnHuntarr.Data.HuntarrDb>(), CancellationToken.None));
    }
}
