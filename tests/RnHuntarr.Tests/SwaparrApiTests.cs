using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>S25: GET /api/swaparr/status and POST /api/swaparr/reset (SWAP-07).</summary>
public sealed class SwaparrApiTests : IAsyncDisposable
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private readonly TestApp _app;
    private readonly HttpClient _http;

    public SwaparrApiTests()
    {
        _app = new TestApp(clock: new FakeTimeProvider(Now), jitterMs: () => 30_000);
        _http = _app.Api();
    }

    public async ValueTask DisposeAsync()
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

    private void Seed(Guid instance, params (long Id, string Name, int Strikes)[] items)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        foreach (var (id, name, strikes) in items)
            db.SwaparrStrikes.Add(new SwaparrStrike
            {
                InstanceId = instance, QueueId = id, Name = name, Status = "downloading", Strikes = strikes,
                LastStrikeAt = strikes > 0 ? Now.AddMinutes(-id) : null, QueuedSince = strikes == 0 ? Now : null,
            });
        db.SwaparrRemoved.Add(new SwaparrRemoved { InstanceId = instance, Hash = $"h{instance}", Name = "old", RemovedAt = Now });
        db.Stats.Add(new InstanceStats { InstanceId = instance, SwaparrRemoved = 4 });
        db.SaveChanges();
    }

    private async Task<JsonElement> Status() => await _http.GetFromJsonAsync<JsonElement>("/api/swaparr/status");

    private int StrikeRows()
    {
        using var scope = _app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HuntarrDb>().SwaparrStrikes.Count();
    }

    [Fact]
    public async Task Status_lists_settings_statistics_and_tracked_items_per_instance()
    {
        var sonarr = await Create("sonarr", "TV");
        var radarr = await Create("radarr", "Movies");
        Seed(sonarr, (1, "Queued.Item", 0), (2, "<b>Stuck</b>", 2), (3, "Slow", 1));

        var status = await Status();
        Assert.False(status.GetProperty("enabled").GetBoolean());
        Assert.Equal(3, status.GetProperty("settings").GetProperty("max_strikes").GetInt32());

        var stats = status.GetProperty("statistics").GetProperty(sonarr.ToString());
        Assert.Equal((3, 2, 4L), (stats.GetProperty("total_tracked").GetInt32(), stats.GetProperty("currently_striked").GetInt32(), stats.GetProperty("removed").GetInt64()));
        var empty = status.GetProperty("statistics").GetProperty(radarr.ToString());
        Assert.Equal((0, 0, 0L), (empty.GetProperty("total_tracked").GetInt32(), empty.GetProperty("currently_striked").GetInt32(), empty.GetProperty("removed").GetInt64()));

        var rows = status.GetProperty("instances").EnumerateArray().ToList();
        Assert.Equal(["TV", "Movies"], rows.Select(r => r.GetProperty("name").GetString())); // by app: Sonarr, Radarr, Lidarr
        var items = rows[0].GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["<b>Stuck</b>", "Slow", "Queued.Item"], items.Select(i => i.GetProperty("name").GetString())); // most strikes first, raw text
        Assert.Equal(("downloading", 2, 2L), (items[0].GetProperty("status").GetString(), items[0].GetProperty("strikes").GetInt32(), items[0].GetProperty("queue_id").GetInt64()));
        Assert.Equal(JsonValueKind.Null, items[2].GetProperty("last_strike_at").ValueKind);
        Assert.False(rows[0].GetProperty("swaparr_enabled").GetBoolean());
    }

    [Fact]
    public async Task Opt_in_is_the_instance_setting()
    {
        var id = await Create("sonarr", "TV");
        (await _http.PutAsJsonAsync($"/api/instances/{id}", new { swaparr_enabled = true })).EnsureSuccessStatusCode();
        (await _http.PutAsJsonAsync("/api/settings/swaparr", new { enabled = true })).EnsureSuccessStatusCode();
        var status = await Status();
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.True(status.GetProperty("instances")[0].GetProperty("swaparr_enabled").GetBoolean());
    }

    [Fact]
    public async Task Reset_clears_one_instance_or_all_and_keeps_removed_items()
    {
        var a = await Create("sonarr", "A");
        var b = await Create("sonarr", "B");
        Seed(a, (1, "x", 1), (2, "y", 2));
        Seed(b, (1, "x", 1));

        var one = await _http.PostAsJsonAsync("/api/swaparr/reset", new { instance_id = a });
        Assert.Equal(2, (await one.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetInt32());
        Assert.Equal(1, StrikeRows());

        var all = await _http.PostAsync("/api/swaparr/reset", null);
        Assert.Equal(1, (await all.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetInt32());
        Assert.Equal(0, StrikeRows());

        using var scope = _app.Services.CreateScope();
        Assert.Equal(2, scope.ServiceProvider.GetRequiredService<HuntarrDb>().SwaparrRemoved.Count()); // re-remove still works
        var unknown = await _http.PostAsJsonAsync("/api/swaparr/reset", new { instance_id = Guid.NewGuid() }); // like the state and stats resets
        Assert.Equal(0, (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetInt32());
    }

    [Fact]
    public async Task Deleting_an_instance_removes_its_swaparr_rows()
    {
        var id = await Create("sonarr", "TV");
        Seed(id, (1, "x", 1));
        (await _http.DeleteAsync($"/api/instances/{id}")).EnsureSuccessStatusCode();
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        Assert.Equal((0, 0), (db.SwaparrStrikes.Count(), db.SwaparrRemoved.Count()));
        Assert.Empty((await Status()).GetProperty("instances").EnumerateArray());
    }

    [Fact]
    public async Task Needs_a_session() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Api(signIn: false).GetAsync("/api/swaparr/status")).StatusCode);
}
