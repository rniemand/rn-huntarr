using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S21: GET /api/state/summary (STATE-06), POST /api/state/reset (STATE-05) and the STATE-07 prune.</summary>
public sealed class StateApiTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public StateApiTests()
    {
        _app = new TestApp(clock: _clock, jitterMs: () => 30_000);
        _http = _app.Api();
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<Guid> Create(string app, string name)
    {
        var response = await _http.PostAsJsonAsync($"/api/apps/{app}/instances", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Searched rows for an instance, each searched the given number of hours ago.</summary>
    private void Searched(Guid instance, params double[] hoursAgo)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var n = db.SearchedEntities.Count();
        foreach (var h in hoursAgo)
            db.SearchedEntities.Add(new SearchedEntity
            {
                InstanceId = instance, EntityType = "episode", EntityKey = (++n).ToString(), LastSearchedAt = Now.AddHours(-h), SearchCount = 1,
            });
        db.SaveChanges();
    }

    private int Rows(Guid instance)
    {
        using var scope = _app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HuntarrDb>().SearchedEntities.Count(s => s.InstanceId == instance);
    }

    private async Task<Dictionary<Guid, JsonElement>> Summary()
    {
        var body = await _http.GetFromJsonAsync<JsonElement>("/api/state/summary");
        Assert.Equal(168, body.GetProperty("research_after_hours").GetInt32());
        return body.GetProperty("instances").EnumerateArray().ToDictionary(i => i.GetProperty("instance_id").GetGuid());
    }

    [Fact]
    public async Task Summary_counts_tracked_and_cooling_items_per_instance()
    {
        var sonarr = await Create("sonarr", "Sonarr");
        var radarr = await Create("radarr", "Radarr");
        var idle = await Create("lidarr", "Lidarr");
        Searched(sonarr, 1, 100, 200, 500); // 168 h cool-down: two cooling, oldest cooling searched 100 h ago
        Searched(radarr, 300);

        var summary = await Summary();

        Assert.Equal((4, 2), (summary[sonarr].GetProperty("tracked").GetInt32(), summary[sonarr].GetProperty("in_cooldown").GetInt32()));
        Assert.Equal(Now.AddHours(68), summary[sonarr].GetProperty("next_eligible_at").GetDateTime().ToUniversalTime());
        Assert.Equal((1, 0), (summary[radarr].GetProperty("tracked").GetInt32(), summary[radarr].GetProperty("in_cooldown").GetInt32()));
        Assert.Equal(JsonValueKind.Null, summary[radarr].GetProperty("next_eligible_at").ValueKind);
        Assert.Equal((0, "Lidarr"), (summary[idle].GetProperty("tracked").GetInt32(), summary[idle].GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Reset_clears_one_instance_one_app_or_everything()
    {
        var (s1, s2, r1) = (await Create("sonarr", "S1"), await Create("sonarr", "S2"), await Create("radarr", "R1"));
        Searched(s1, 1, 2);
        Searched(s2, 3);
        Searched(r1, 4, 5, 6);

        async Task<int> Reset(object? body)
        {
            var response = body is null ? await _http.PostAsync("/api/state/reset", null) : await _http.PostAsJsonAsync("/api/state/reset", body);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetInt32();
        }

        Assert.Equal(2, await Reset(new { instance_id = s1 }));
        Assert.Equal((0, 1, 3), (Rows(s1), Rows(s2), Rows(r1)));
        Assert.Equal(1, await Reset(new { app = "sonarr" }));
        Assert.Equal((0, 0, 3), (Rows(s1), Rows(s2), Rows(r1)));
        Assert.Equal(3, await Reset(null));
        Assert.Equal(0, Rows(r1));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/state/reset", new { app = "readarr" })).StatusCode);
    }

    [Fact]
    public async Task Stats_reset_still_works_through_the_shared_scope()
    {
        var sonarr = await Create("sonarr", "Sonarr");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Stats.Add(new InstanceStats { InstanceId = sonarr, Hunted = 3 });
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsJsonAsync("/api/stats/reset", new { instance_id = sonarr })).StatusCode);
        Assert.Equal(0, (await _http.GetFromJsonAsync<JsonElement>("/api/stats")).GetProperty("apps").GetProperty("sonarr").GetProperty("hunted").GetInt64());
    }
}

public sealed class StatePruneTests : IDisposable
{
    private readonly HuntHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Theory]
    [InlineData(168, new[] { "fresh", "29 days" })]                   // floor of 30 days
    [InlineData(24 * 60, new[] { "fresh", "29 days", "45 days" })]    // a longer cool-down keeps more
    public async Task Prune_drops_rows_older_than_the_cooldown_or_30_days(int hours, string[] kept)
    {
        var db = _h.Db();
        db.GeneralSettings.Single().ResearchAfterHours = hours;
        var now = _h.Clock.GetUtcNow().UtcDateTime;
        foreach (var (key, days) in new[] { ("fresh", 1), ("29 days", 29), ("45 days", 45), ("90 days", 90) })
            db.SearchedEntities.Add(new SearchedEntity { InstanceId = _h.Instance.Id, EntityType = "episode", EntityKey = key, LastSearchedAt = now.AddDays(-days) });
        db.SaveChanges();

        await DailyPruner.PruneState(_h.Db(), _h.Clock);

        Assert.Equal(kept.Order(), _h.Db().SearchedEntities.Select(s => s.EntityKey).AsEnumerable().Order());
    }
}
