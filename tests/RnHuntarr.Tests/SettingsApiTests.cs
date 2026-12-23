using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using Serilog.Core;
using Serilog.Events;

namespace RnHuntarr.Tests;

public sealed class SettingsApiTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private readonly TestApp _app = new();
    private readonly HttpClient _http;
    private readonly List<Guid?> _changes = [];

    public SettingsApiTests()
    {
        _http = _app.Api();
        _app.Services.GetRequiredService<SettingsChanged>().Changed += id => _changes.Add(id);
    }

    private async Task<(HttpStatusCode Status, JsonObject Body, string Raw)> Send(HttpMethod method, string url, object? body = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        using var res = await _http.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, raw.Length > 0 && raw[0] == '{' ? JsonNode.Parse(raw)!.AsObject() : [], raw);
    }

    private static string[] ErrorFields(JsonObject problem) => problem["errors"]!.AsObject().Select(e => e.Key).ToArray();

    private HuntarrDb Db() => _app.Services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    private async Task<Guid> CreateSonarr(object? body = null)
    {
        var (status, json, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", body ?? new { });
        Assert.Equal(HttpStatusCode.Created, status);
        return json["id"]!.GetValue<Guid>();
    }

    // --- primary (HOME-01) --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task One_primary_per_app_set_only_by_its_endpoint_and_handed_on_when_deleted()
    {
        var first = await CreateSonarr(new { name = "B" });
        var second = await CreateSonarr(new { name = "C", primary = true });
        var third = await CreateSonarr(new { name = "D" });
        var radarr = (await Send(HttpMethod.Post, "/api/apps/radarr/instances", new { })).Body["id"]!.GetValue<Guid>();
        Guid[] Primaries() => Db().Instances.Where(i => i.Primary && i.DeletedAt == null).Select(i => i.Id).ToArray();
        Assert.Equal(new[] { first, radarr }.Order(), Primaries().Order());

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, $"/api/instances/{second}", new { primary = true })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Post, $"/api/instances/{third}/primary")).Status);
        Assert.Equal(new[] { third, radarr }.Order(), Primaries().Order());

        await Send(HttpMethod.Delete, $"/api/instances/{third}");
        Assert.Equal(new[] { first, radarr }.Order(), Primaries().Order()); // next by name among the rest
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Post, $"/api/instances/{third}/primary")).Status);
    }

    // --- general ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task General_settings_get_defaults_and_partial_put()
    {
        var (_, get, _) = await Send(HttpMethod.Get, "/api/settings/general");
        Assert.Equal(168, get["research_after_hours"]!.GetValue<int>());
        Assert.Equal("login", get["auth_mode"]!.GetValue<string>());
        Assert.False(get.ContainsKey("id"));
        Assert.Equal((3, 15, 30, 60), (get["sabnzbd_queue_refresh"]!.GetValue<int>(), get["sabnzbd_stats_refresh"]!.GetValue<int>(),
            get["sonarr_queue_refresh"]!.GetValue<int>(), get["radarr_stats_refresh"]!.GetValue<int>())); // REFRESH-01

        var (status, put, _) = await Send(HttpMethod.Put, "/api/settings/general", new { research_after_hours = 24, trusted_proxies = new[] { "10.0.0.0/8" } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(24, put["research_after_hours"]!.GetValue<int>());
        Assert.Equal(120, put["api_timeout"]!.GetValue<int>()); // untouched
        Assert.Equal(["10.0.0.0/8"], Db().GeneralSettings.Single().TrustedProxies);
        Assert.Equal([null], _changes);
    }

    [Fact]
    public async Task General_put_with_debug_mode_switches_log_level_live()
    {
        var level = _app.Services.GetRequiredService<LoggingLevelSwitch>();
        Assert.Equal(LogEventLevel.Information, level.MinimumLevel);
        await Send(HttpMethod.Put, "/api/settings/general", new { debug_mode = true });
        Assert.Equal(LogEventLevel.Debug, level.MinimumLevel);
    }

    [Theory]
    [InlineData("""{"api_timeout":5}""", "api_timeout")]
    [InlineData("""{"api_timeout":"soon"}""", "api_timeout")]
    [InlineData("""{"auth_mode":null}""", "auth_mode")]
    [InlineData("""{"auth_mode":"sso"}""", "auth_mode")]
    [InlineData("""{"trusted_proxies":["nope"]}""", "trusted_proxies")]
    [InlineData("""{"sabnzbd_queue_refresh":0}""", "sabnzbd_queue_refresh")]
    [InlineData("""{"lidarr_status_refresh":4}""", "lidarr_status_refresh")]
    public async Task General_put_rejects_invalid_input_with_field_errors(string body, string field)
    {
        var (status, problem, _) = await Send(HttpMethod.Put, "/api/settings/general", JsonNode.Parse(body));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([field], ErrorFields(problem));
        Assert.Equivalent(new GeneralSettings(), Db().GeneralSettings.Single()); // nothing saved
        Assert.Empty(_changes);
    }

    // --- app defaults ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task App_defaults_get_and_put()
    {
        var (_, get, _) = await Send(HttpMethod.Get, "/api/apps/radarr/defaults");
        Assert.Equal("radarr", get["app"]!.GetValue<string>());
        Assert.Equal("physical", get["release_type"]!.GetValue<string>());

        var (status, put, _) = await Send(HttpMethod.Put, "/api/apps/sonarr/defaults", new { missing_mode = "shows", app = "radarr" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("sonarr", "shows"), (put["app"]!.GetValue<string>(), put["missing_mode"]!.GetValue<string>()));

        var (bad, problem, _) = await Send(HttpMethod.Put, "/api/apps/sonarr/defaults", new { release_type = "digital" });
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Equal(["release_type"], ErrorFields(problem));
    }

    [Theory]
    [InlineData("/api/apps/whisparr/defaults")]
    [InlineData("/api/apps/0/defaults")]
    [InlineData("/api/apps/whisparr/instances")]
    [InlineData("/api/apps/readarr/defaults")] // dropped from v1 (D-20)
    [InlineData("/api/apps/readarr/instances")]
    public async Task Unknown_app_is_404(string url) =>
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, url)).Status);

    // --- instances -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_fills_from_app_defaults_and_names_automatically()
    {
        await Send(HttpMethod.Put, "/api/apps/sonarr/defaults", new { sleep_duration = 3600, missing_mode = "season_packs" });
        _changes.Clear();

        var (status, first, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { api_url = "http://sonarr:8989/", api_key = Key });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("Sonarr 1", first["name"]!.GetValue<string>());
        Assert.Equal("http://sonarr:8989", first["api_url"]!.GetValue<string>());
        Assert.Equal(3600, first["sleep_duration"]!.GetValue<int>());
        Assert.Equal("season_packs", first["missing_mode"]!.GetValue<string>());
        Assert.True(first["has_api_key"]!.GetValue<bool>());
        Assert.True(first["enabled"]!.GetValue<bool>());

        var (_, second, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { name = "4K", hourly_cap = 5 });
        Assert.Equal(("4K", 5, false), (second["name"]!.GetValue<string>(), second["hourly_cap"]!.GetValue<int>(), second["has_api_key"]!.GetValue<bool>()));
        var (_, third, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { });
        Assert.Equal("Sonarr 2", third["name"]!.GetValue<string>());

        Assert.Equal(3, _changes.Count);
        Assert.All(_changes, c => Assert.NotNull(c));
    }

    [Fact]
    public async Task Api_key_is_never_returned()
    {
        var id = await CreateSonarr(new { api_url = "http://sonarr:8989", api_key = Key });
        var raws = new[]
        {
            (await Send(HttpMethod.Get, "/api/apps/sonarr/instances")).Raw,
            (await Send(HttpMethod.Get, $"/api/instances/{id}")).Raw,
            (await Send(HttpMethod.Put, $"/api/instances/{id}", new { name = "Renamed" })).Raw,
        };
        Assert.All(raws, r => Assert.DoesNotContain(Key, r));
        Assert.All(raws, r => Assert.DoesNotContain("\"api_key\"", r));
        Assert.Equal(Key, Db().Instances.Single().ApiKey);
    }

    [Fact]
    public async Task Update_is_partial_keeps_key_and_protects_owned_fields()
    {
        var id = await CreateSonarr(new { api_url = "http://sonarr:8989", api_key = Key });

        var (status, body, _) = await Send(HttpMethod.Put, $"/api/instances/{id}",
            new { name = "Main", upgrade_count = 3, paused = true, cap_override = 5, app = "radarr", id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, status);
        var saved = Db().Instances.Single();
        Assert.Equal((id, ArrApp.Sonarr, "Main", 3, false, (int?)null, Key),
            (saved.Id, saved.App, saved.Name, saved.UpgradeCount, saved.Paused, saved.CapOverride, saved.ApiKey));
        Assert.Equal("http://sonarr:8989", body["api_url"]!.GetValue<string>());

        await Send(HttpMethod.Put, $"/api/instances/{id}", new { api_key = (string?)null });
        Assert.Equal(Key, Db().Instances.Single().ApiKey);
        await Send(HttpMethod.Put, $"/api/instances/{id}", new { api_key = "new-key" });
        Assert.Equal("new-key", Db().Instances.Single().ApiKey);
    }

    [Fact]
    public async Task Update_validates_ranges_and_app_modes()
    {
        var id = await CreateSonarr();
        var (status, problem, _) = await Send(HttpMethod.Put, $"/api/instances/{id}", new { hourly_cap = 0, missing_mode = "album", api_url = "ftp://x" });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["api_url", "hourly_cap", "missing_mode"], ErrorFields(problem).Order());
    }

    [Fact]
    public async Task Duplicate_url_and_name_are_rejected_within_an_app()
    {
        await CreateSonarr(new { name = "Main", api_url = "http://sonarr:8989" });

        var (s1, p1, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { api_url = "HTTP://SONARR:8989/" });
        Assert.Equal(HttpStatusCode.BadRequest, s1);
        Assert.Equal(["api_url"], ErrorFields(p1)); // HUNT-12

        var (s2, p2, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { name = "main" });
        Assert.Equal(HttpStatusCode.BadRequest, s2);
        Assert.Equal(["name"], ErrorFields(p2));

        var other = await CreateSonarr(new { name = "Other", api_url = "http://other:8989" });
        var (s3, p3, _) = await Send(HttpMethod.Put, $"/api/instances/{other}", new { api_url = "http://sonarr:8989" });
        Assert.Equal(HttpStatusCode.BadRequest, s3);
        Assert.Equal(["api_url"], ErrorFields(p3));

        // Same URL on a different app is fine, and two instances may both have no URL yet.
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/api/apps/radarr/instances", new { api_url = "http://sonarr:8989" })).Status);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { })).Status);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { })).Status);
    }

    [Fact]
    public async Task Tenth_instance_is_rejected()
    {
        for (var n = 1; n <= 9; n++) await CreateSonarr();
        var (status, problem, _) = await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(["instances"], ErrorFields(problem));

        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/api/apps/radarr/instances", new { })).Status);
    }

    [Fact]
    public async Task Delete_is_soft_and_frees_name_url_and_slot()
    {
        for (var n = 1; n <= 8; n++) await CreateSonarr();
        var id = await CreateSonarr(new { name = "Main", api_url = "http://sonarr:8989", api_key = Key });
        _changes.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/api/instances/{id}")).Status);
        Assert.Equal([id], _changes);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/api/instances/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Put, $"/api/instances/{id}", new { })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/api/instances/{id}")).Status);

        var row = Db().Instances.Single(i => i.Id == id); // kept for history (CFG-07)
        Assert.NotNull(row.DeletedAt);
        Assert.Equal("", row.ApiKey);

        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/api/apps/sonarr/instances", new { name = "Main", api_url = "http://sonarr:8989" })).Status);
    }

    [Fact]
    public async Task Delete_removes_state_stats_and_caps_but_keeps_history()
    {
        var id = await CreateSonarr();
        var keep = await CreateSonarr();
        var db = Db();
        foreach (var i in new[] { id, keep })
        {
            db.SearchedEntities.Add(new() { InstanceId = i, EntityType = "episode", EntityKey = "1", LastSearchedAt = DateTime.UtcNow, SearchCount = 1 });
            db.HuntSkips.Add(new() { InstanceId = i, EntityType = "episode", EntityKey = "1" });
            db.Stats.Add(new() { InstanceId = i, Hunted = 3 });
            db.HourlyCaps.Add(new() { InstanceId = i, HourStart = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc), Commands = 1 });
            db.History.Add(new() { InstanceId = i, DisplayName = "x", EntityKey = "episode:1", App = "sonarr", Operation = "missing", Timestamp = DateTime.UtcNow }); // or the daily prune may take it
        }
        db.SaveChanges();

        await Send(HttpMethod.Delete, $"/api/instances/{id}");

        var after = Db(); // CFG-07, STATE-08
        Assert.Equal([keep], after.SearchedEntities.Select(s => s.InstanceId));
        Assert.Equal([keep], after.HuntSkips.Select(s => s.InstanceId));
        Assert.Equal([keep], after.Stats.Select(s => s.InstanceId));
        Assert.Equal([keep], after.HourlyCaps.Select(s => s.InstanceId));
        Assert.Equal(2, after.History.Count());
    }

    [Fact]
    public async Task List_returns_live_instances_of_the_app_only()
    {
        var a = await CreateSonarr(new { name = "B" });
        await CreateSonarr(new { name = "A" });
        await Send(HttpMethod.Post, "/api/apps/radarr/instances", new { });
        await Send(HttpMethod.Delete, $"/api/instances/{a}");

        using var res = await _http.GetAsync("/api/apps/sonarr/instances");
        var names = JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray().Select(i => i!["name"]!.GetValue<string>());
        Assert.Equal(["A"], names);
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }
}
