using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S15: GET /api/stats, POST /api/stats/reset (STAT-02) and GET /api/hourly-caps (CAP-04).</summary>
public sealed class StatsEndpointsTests : IAsyncDisposable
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
            db.HourlyCaps.Add(new HourlyCap { InstanceId = plain, HourStart = hour, Commands = 8, Items = 20 });
            db.HourlyCaps.Add(new HourlyCap { InstanceId = plain, HourStart = hour.AddHours(-1), Commands = 10, Items = 10 });
            db.Instances.Single(i => i.Id == limited).CapOverride = 3;
        });

        var caps = (await Json("/api/hourly-caps")).EnumerateArray().ToDictionary(c => c.GetProperty("instance_id").GetGuid());
        var p = caps[plain];
        Assert.Equal((8, 20, 10), (p.GetProperty("commands_this_hour").GetInt32(), p.GetProperty("items_this_hour").GetInt32(), p.GetProperty("limit").GetInt32()));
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

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
