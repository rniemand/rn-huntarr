using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S15: GET /api/stats, POST /api/stats/reset (STAT-02) and GET /api/hourly-caps (CAP-04).</summary>
public sealed class StatsEndpointsTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 40, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public StatsEndpointsTests()
    {
        _clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        _app = new TestApp(clock: _clock, jitterMs: () => 30_000);
        _http = _app.Api();
    }

    private async Task<Guid> Create(string app, object? body = null)
    {
        var response = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", body ?? new { });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private void Seed(Action<HuntarrDb> seed)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        seed(db);
        db.SaveChanges();
    }

    private async Task<JsonElement> Json(string path) => await _http.GetFromJsonAsync<JsonElement>(path);

    [Fact]
    public async Task Stats_roll_up_per_app_and_list_every_live_instance()
    {
        var (s1, s2, r1) = (await Create("sonarr"), await Create("sonarr"), await Create("radarr"));
        Seed(db => db.Stats.AddRange(
            new InstanceStats { InstanceId = s1, Hunted = 5, Upgraded = 1 },
            new InstanceStats { InstanceId = s2, Hunted = 2 },
            new InstanceStats { InstanceId = r1, Upgraded = 4 }));

        var apps = (await Json("/api/stats")).GetProperty("apps");
        var sonarr = apps.GetProperty("sonarr");
        Assert.Equal((7, 1), (sonarr.GetProperty("hunted").GetInt64(), sonarr.GetProperty("upgraded").GetInt64()));
        Assert.Equal(5, sonarr.GetProperty("instances").GetProperty(s1.ToString()).GetProperty("hunted").GetInt64());
        Assert.Equal(4, apps.GetProperty("radarr").GetProperty("upgraded").GetInt64());
        Assert.Empty(apps.GetProperty("lidarr").GetProperty("instances").EnumerateObject()); // unconfigured app still listed
        Assert.False(apps.TryGetProperty("readarr", out _)); // dropped from v1 (D-20)

        var fresh = await Create("lidarr");
        Assert.Equal(0, (await Json("/api/stats")).GetProperty("apps").GetProperty("lidarr").GetProperty("instances")
            .GetProperty(fresh.ToString()).GetProperty("hunted").GetInt64()); // no stats row yet = zeros
    }

    [Fact]
    public async Task Reset_clears_an_instance_an_app_or_everything()
    {
        var (s1, s2, r1) = (await Create("sonarr"), await Create("sonarr"), await Create("radarr"));
        Seed(db => db.Stats.AddRange(
            new InstanceStats { InstanceId = s1, Hunted = 5 }, new InstanceStats { InstanceId = s2, Hunted = 2 },
            new InstanceStats { InstanceId = r1, Hunted = 4 }));
        async Task<long> Hunted(string app) => (await Json("/api/stats")).GetProperty("apps").GetProperty(app).GetProperty("hunted").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsJsonAsync("/api/stats/reset", new { instance_id = s1 })).StatusCode);
        Assert.Equal((2L, 4L), (await Hunted("sonarr"), await Hunted("radarr")));

        await _http.PostAsJsonAsync("/api/stats/reset", new { app = "sonarr" });
        Assert.Equal((0L, 4L), (await Hunted("sonarr"), await Hunted("radarr")));

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/stats/reset", new { app = "plex" })).StatusCode);
        var broken = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("/api/stats/reset", broken)).StatusCode);
        Assert.Equal((0L, 4L), (await Hunted("sonarr"), await Hunted("radarr"))); // nothing reset by bad requests

        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/api/stats/reset", null)).StatusCode); // no body = all
        Assert.Equal(0L, await Hunted("radarr"));
    }

    [Fact]
    public async Task Hourly_caps_show_this_hours_bucket_and_the_override()
    {
        var plain = await Create("sonarr", new { hourly_cap = 10 });
        var limited = await Create("radarr", new { hourly_cap = 30 });
        var hour = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
        Seed(db =>
        {
            db.HourlyCaps.Add(new HourlyCap { InstanceId = plain, HourStart = hour, Commands = 8, Items = 20, UpgradeCommands = 3, UpgradeItems = 5 });
            db.HourlyCaps.Add(new HourlyCap { InstanceId = plain, HourStart = hour.AddHours(-1), Commands = 10, Items = 10 });
            db.Instances.Single(i => i.Id == limited).CapOverride = 3;
        });

        var caps = (await Json("/api/hourly-caps")).EnumerateArray().ToDictionary(c => c.GetProperty("instance_id").GetGuid());
        var p = caps[plain];
        Assert.Equal((8, 20, 10), (p.GetProperty("commands_this_hour").GetInt32(), p.GetProperty("items_this_hour").GetInt32(), p.GetProperty("limit").GetInt32()));
        Assert.Equal((3, 5), (p.GetProperty("upgrade_commands_this_hour").GetInt32(), p.GetProperty("upgrade_items_this_hour").GetInt32())); // CAP-06
        Assert.Equal(JsonValueKind.Null, p.GetProperty("cap_override").ValueKind);
        var l = caps[limited];
        Assert.Equal((0, 3, 30, 3), (l.GetProperty("commands_this_hour").GetInt32(), l.GetProperty("limit").GetInt32(),
            l.GetProperty("hourly_cap").GetInt32(), l.GetProperty("cap_override").GetInt32())); // CAP-05

        _clock.Advance(TimeSpan.FromMinutes(20)); // 11:00: a new bucket
        Assert.Equal(0, (await Json("/api/hourly-caps")).EnumerateArray().Single(c => c.GetProperty("instance_id").GetGuid() == plain)
            .GetProperty("commands_this_hour").GetInt32());
    }

    [Fact]
    public async Task Deleted_instances_are_left_out()
    {
        var gone = await Create("sonarr");
        await _http.DeleteAsync($"/api/instances/{gone}");
        Assert.Empty((await Json("/api/hourly-caps")).EnumerateArray());
        Assert.Empty((await Json("/api/stats")).GetProperty("apps").GetProperty("sonarr").GetProperty("instances").EnumerateObject());
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync() => await _app.DisposeAsync();

    private const string Key = "0123456789abcdef0123456789abcdef";

    private static Task<HttpResponseMessage> Reply(string path) => Task.FromResult(path switch
    {
        _ when path.StartsWith("wanted/missing") => FakeArr.Json(FakeArr.Fixture("sonarr/wanted-missing.json")),
        _ when path.StartsWith("wanted/cutoff") => FakeArr.Json(FakeArr.Fixture("sonarr/wanted-cutoff.json")),
        _ when path.StartsWith("calendar") => FakeArr.Json(FakeArr.Fixture("sonarr/calendar.json")),
        _ when path.StartsWith("queue") => FakeArr.Json(FakeArr.Fixture("sonarr/queue-page1-size1.json")),
        _ => FakeArr.Status(HttpStatusCode.NotFound),
    });

    [Fact]
    public async Task Library_stats_count_missing_cutoff_upcoming_and_queue()
    {
        var id = await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });
        _app.Arr.Respond = (path, _) => Reply(path);

        var entry = Assert.Single((await Json("/api/library-stats")).EnumerateArray());
        Assert.Equal(id, entry.GetProperty("instance_id").GetGuid());
        Assert.True(entry.GetProperty("online").GetBoolean());
        var c = entry.GetProperty("counts");
        Assert.Equal((7, 1, 3, 7, 7), (c.GetProperty("missing").GetInt32(), c.GetProperty("cutoff_unmet").GetInt32(),
            c.GetProperty("upcoming").GetInt32(), c.GetProperty("upcoming_days").GetInt32(), c.GetProperty("queue").GetInt32()));
        var urls = _app.Arr.Requests.Select(r => r.Url).ToList();
        Assert.Contains("http://sonarr:8989/api/v3/wanted/missing?page=1&pageSize=1&monitored=true", urls);
        Assert.Contains("http://sonarr:8989/api/v3/calendar?start=2026-12-09T10:40:00Z&end=2026-12-16T10:40:00Z", urls);
    }

    [Theory] // HOME-05
    [InlineData("""{"errors": true, "warnings": true}""", "error")]
    [InlineData("""{"errors": false, "warnings": true}""", "warning")]
    [InlineData("""{"errors": false, "warnings": false, "unknownErrors": true, "unknownWarnings": true}""", null)]
    [InlineData(null, null)] // no such endpoint
    public async Task Library_stats_say_when_the_queue_has_a_problem(string? status, string? expected)
    {
        await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });
        _app.Arr.Respond = (path, _) => path != "queue/status" ? Reply(path)
            : Task.FromResult(status is null ? FakeArr.Status(HttpStatusCode.NotFound) : FakeArr.Json(status));

        var c = Assert.Single((await Json("/api/library-stats")).EnumerateArray()).GetProperty("counts");
        Assert.Equal(expected, c.GetProperty("queue_problem").GetString());
        Assert.Equal(7, c.GetProperty("queue").GetInt32());
    }

    [Fact]
    public async Task Library_stats_leave_out_missing_endpoints_and_use_a_longer_window_for_films()
    {
        await Create("radarr", new { api_url = "http://radarr:7878", api_key = Key });
        _app.Arr.Respond = (path, _) => path.StartsWith("wanted/") ? Task.FromResult(FakeArr.Status(HttpStatusCode.NotFound)) : Reply(path);

        var c = Assert.Single((await Json("/api/library-stats")).EnumerateArray()).GetProperty("counts");
        Assert.Equal(JsonValueKind.Null, c.GetProperty("missing").ValueKind); // an old Radarr without wanted/*
        Assert.Equal(30, c.GetProperty("upcoming_days").GetInt32());
        Assert.Contains(_app.Arr.Requests, r => r.Url.EndsWith("end=2027-01-08T10:40:00Z"));
    }

    [Theory]
    [InlineData("wanted/missing", "missing")]
    [InlineData("wanted/cutoff", "cutoff_unmet")]
    [InlineData("calendar", "upcoming")]
    [InlineData("queue?", "queue")]
    public async Task Library_stats_keep_the_other_counts_when_one_fails(string failing, string field)
    {
        await Create("sonarr", new { api_url = "http://sonarr:8989", api_key = Key });
        _app.Arr.Respond = (path, _) => path.StartsWith(failing) ? Task.FromResult(FakeArr.Status(HttpStatusCode.Unauthorized)) : Reply(path);

        var entry = Assert.Single((await Json("/api/library-stats")).EnumerateArray());
        Assert.True(entry.GetProperty("online").GetBoolean());
        Assert.NotNull(entry.GetProperty("error").GetString());
        foreach (var name in new[] { "missing", "cutoff_unmet", "upcoming", "queue" })
            Assert.Equal(name == field ? JsonValueKind.Null : JsonValueKind.Number, entry.GetProperty("counts").GetProperty(name).ValueKind);
    }

    [Fact]
    public async Task Library_stats_report_disabled_unconfigured_and_unreachable_instances()
    {
        var off = await Create("lidarr", new { api_url = "http://lidarr:8686", api_key = Key, enabled = false });
        var blank = await Create("sonarr");
        var bad = await Create("radarr", new { api_url = "http://radarr:7878", api_key = Key });
        _app.Arr.Respond = (_, _) => Task.FromResult(FakeArr.Status(HttpStatusCode.Unauthorized));

        var byId = (await Json("/api/library-stats")).EnumerateArray().ToDictionary(e => e.GetProperty("instance_id").GetGuid());
        Assert.Equal("Disabled.", byId[off].GetProperty("error").GetString());
        Assert.Equal("Add the URL and API key first.", byId[blank].GetProperty("error").GetString());
        Assert.False(byId[bad].GetProperty("online").GetBoolean());
        Assert.Contains("API key", byId[bad].GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, byId[bad].GetProperty("counts").ValueKind);
        Assert.DoesNotContain(_app.Arr.Requests, r => r.Url.Contains("lidarr"));
    }
}
