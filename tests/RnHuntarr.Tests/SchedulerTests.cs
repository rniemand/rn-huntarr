using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Data;
using RnHuntarr.Engine;

namespace RnHuntarr.Tests;

/// <summary>S26: the scheduler on a fake clock (SCHED-02..06, SCHED-09, DEF-02). The harness clock starts Wed 2026-12-09 10:15 UTC.</summary>
public sealed class SchedulerTests : IDisposable
{
    private readonly HuntHarness _h = new();
    private readonly SettingsChanged _changed = new();
    private int _published;
    private readonly Instance _b, _c; // _h.Instance is Sonarr "A"; _b Sonarr (disabled by the user), _c Radarr

    public SchedulerTests()
    {
        _changed.Changed += _ => _published++;
        var db = _h.Db();
        _b = AppDefaults.BuiltIn(ArrApp.Sonarr).NewInstance("B");
        _b.Enabled = false;
        _c = AppDefaults.BuiltIn(ArrApp.Radarr).NewInstance("C");
        db.Instances.AddRange(_b, _c);
        db.SaveChanges();
    }

    public void Dispose() => _h.Dispose();

    private Scheduler NewScheduler() => new(_h.Scopes, _changed, _h.Clock, new(_h.Clock, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()), new ListLogger<Scheduler>(_h.Log));

    private Schedule Add(int hour, int minute, string action = "pause", string target = "global", params string[] days)
    {
        var s = new Schedule { Hour = hour, Minute = minute, Action = action, Target = target, Days = [.. days] };
        var db = _h.Db();
        db.Schedules.Add(s);
        db.SaveChanges();
        return s;
    }

    private void At(int day, int hour, int minute, int second = 0) =>
        _h.Clock.AdjustTime(new DateTimeOffset(2026, 12, day, hour, minute, second, TimeSpan.Zero));

    private List<ScheduleRun> Runs => _h.Db().ScheduleRuns.OrderBy(r => r.Id).ToList();

    private Dictionary<string, Instance> Instances => _h.Db().Instances.ToDictionary(i => i.Id == _h.Instance.Id ? "A" : i.Name);

    [Theory]
    [InlineData(19, 59, false)] // a second early
    [InlineData(20, 0, true)]
    [InlineData(23, 59, true)]  // last second of the 4-minute window
    [InlineData(24, 0, false)]  // window over: missed windows are not caught up
    [InlineData(30, 0, false)]
    public async Task Fires_inside_the_four_minute_window_only(int minute, int second, bool fires)
    {
        Add(10, 20);
        At(9, 10, minute, second);
        await NewScheduler().Tick();
        Assert.Equal(fires ? 1 : 0, Runs.Count);
    }

    [Fact]
    public async Task Fires_once_a_day_even_across_a_restart()
    {
        Add(10, 20);
        At(9, 10, 20);
        await NewScheduler().Tick();
        At(9, 10, 21);
        await NewScheduler().Tick(); // a fresh scheduler, as after a restart inside the window
        Assert.Single(Runs);
        Assert.Equal(new DateOnly(2026, 12, 9), _h.Db().Schedules.Single().LastFiredOn);

        At(10, 10, 22);
        await NewScheduler().Tick();
        Assert.Equal(2, Runs.Count);
    }

    [Fact]
    public async Task Only_fires_on_the_listed_days()
    {
        Add(10, 20, days: "wednesday");
        At(10, 10, 20); // Thursday
        await NewScheduler().Tick();
        Assert.Empty(Runs);
        At(16, 10, 20); // next Wednesday
        await NewScheduler().Tick();
        Assert.Single(Runs);
    }

    [Fact]
    public async Task A_window_crossing_midnight_belongs_to_the_day_it_started()
    {
        Add(23, 58, days: "wednesday");
        At(10, 0, 1); // Thursday 00:01, inside Wednesday 23:58's window
        await NewScheduler().Tick();
        Assert.Single(Runs);
        Assert.Equal(new DateOnly(2026, 12, 9), _h.Db().Schedules.Single().LastFiredOn);
        At(10, 0, 2);
        await NewScheduler().Tick();
        Assert.Single(Runs);
    }

    [Fact]
    public async Task Times_are_in_the_container_time_zone()
    {
        _h.Clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2"));
        Add(12, 20);
        At(9, 12, 20); // 14:20 local
        await NewScheduler().Tick();
        Assert.Empty(Runs);
        At(10, 10, 20); // 12:20 local
        await NewScheduler().Tick();
        Assert.Single(Runs);
    }

    [Fact]
    public async Task Disabled_entries_never_fire()
    {
        Add(10, 20);
        var db = _h.Db();
        db.Schedules.Single().Enabled = false;
        db.SaveChanges();
        At(9, 10, 20);
        await NewScheduler().Tick();
        Assert.Empty(Runs);
    }

    public static TheoryData<string, string, string[]> ActionTargets()
    {
        var data = new TheoryData<string, string, string[]>();
        foreach (var action in new[] { "pause", "resume", "api-5", "restore-cap" })
        {
            data.Add(action, "global", ["A", "B", "C"]);
            data.Add(action, "app:sonarr", ["A", "B"]);
            data.Add(action, "instance:C", ["C"]);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ActionTargets))]
    public async Task Each_action_changes_exactly_its_targets_and_never_enabled(string action, string target, string[] changed)
    {
        var db = _h.Db();
        foreach (var i in db.Instances) // the opposite of what the action sets
            (i.Paused, i.CapOverride) = (action == "resume", action == "restore-cap" ? 40 : null);
        db.SaveChanges();
        Add(10, 20, action, target == "instance:C" ? $"instance:{_c.Id}" : target);
        At(9, 10, 20);

        await NewScheduler().Tick();

        var run = Assert.Single(Runs);
        Assert.Equal("success", run.Status);
        foreach (var (name, i) in Instances)
        {
            var hit = changed.Contains(name);
            switch (action)
            {
                case "pause": Assert.Equal(hit, i.Paused); break;
                case "resume": Assert.Equal(!hit, i.Paused); break;
                case "api-5": Assert.Equal(hit ? 5 : null, i.CapOverride); break;
                case "restore-cap": Assert.Equal(hit ? null : 40, i.CapOverride); break;
            }
            Assert.Equal(name != "B", i.Enabled); // DEF-02: the user's choice stays
            Assert.Equal(20, i.HourlyCap);        // D-11: the configured cap is kept
        }
        Assert.Equal(1, _published); // loops reload
    }

    [Fact]
    public async Task Problems_are_logged_as_runs()
    {
        var gone = Add(10, 20, "pause", $"instance:{_c.Id}");
        Add(10, 20, "pause", "app:lidarr");
        var db = _h.Db();
        db.Instances.Single(i => i.Id == _c.Id).DeletedAt = _h.Clock.GetUtcNow();
        db.SaveChanges();
        At(9, 10, 20);

        await NewScheduler().Tick();

        Assert.Equal([("error", "The instance no longer exists."), ("skipped", "No instances to change.")],
            Runs.OrderBy(r => r.ScheduleId == gone.Id ? 0 : 1).Select(r => (r.Status, r.Message)));
        Assert.Equal(0, _published);
        Assert.Contains(_h.Log.Lines, l => l.StartsWith("Warning: Schedule pause on instance:"));
    }

    [Fact]
    public async Task Keeps_the_last_50_runs()
    {
        var db = _h.Db();
        for (var i = 0; i < 60; i++) db.ScheduleRuns.Add(new ScheduleRun { Message = $"old {i}" });
        db.SaveChanges();
        Add(10, 20);
        At(9, 10, 20);
        await NewScheduler().Tick();
        var runs = Runs;
        Assert.Equal(50, runs.Count);
        Assert.Equal("old 11", runs[0].Message);
        Assert.Equal("Paused 3 instances.", runs[^1].Message);
    }

    [Theory]
    [InlineData("api-1", 1)]
    [InlineData("api-500", 500)]
    [InlineData("api-501", null)]
    [InlineData("api-0", null)]
    [InlineData("api-05", null)]
    [InlineData("api-", null)]
    [InlineData("API-5", null)]
    public void Parses_api_limits(string action, int? limit) => Assert.Equal(limit, Scheduler.ParseApiLimit(action));
}

/// <summary>S26: /api/schedules CRUD and history (SCHED-06, SCHED-07) and DELETE /api/instances/{id}/cap-override.</summary>
public sealed class ScheduleApiTests : IAsyncLifetime
{
    private readonly TestApp _app = new(clock: new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 15, 0, TimeSpan.Zero)), jitterMs: () => 30_000);
    private readonly HttpClient _http;

    public ScheduleApiTests() => _http = _app.Api();

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<Guid> CreateInstance()
    {
        var r = await _http.PostAsJsonAsync("/api/apps/sonarr/instances", new { name = "TV" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Body(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Creates_lists_updates_and_deletes()
    {
        var created = await _http.PostAsJsonAsync("/api/schedules", new { hour = 22, minute = 5, days = new[] { "Sunday", "monday", "monday" }, action = "api-10", target = "app:sonarr" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var s = await Body(created);
        Assert.Equal(["monday", "sunday"], s.GetProperty("days").EnumerateArray().Select(d => d.GetString()));
        Assert.True(s.GetProperty("enabled").GetBoolean());
        var id = s.GetProperty("id").GetGuid();
        await _http.PostAsJsonAsync("/api/schedules", new { hour = 6, minute = 0, action = "resume", target = "global" });

        var list = await _http.GetFromJsonAsync<JsonElement>("/api/schedules");
        Assert.Equal([6, 22], list.EnumerateArray().Select(x => x.GetProperty("hour").GetInt32()));

        var toggled = await Body(await _http.PutAsJsonAsync($"/api/schedules/{id}", new { enabled = false }));
        Assert.Equal((false, 22, "api-10"), (toggled.GetProperty("enabled").GetBoolean(), toggled.GetProperty("hour").GetInt32(), toggled.GetProperty("action").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/schedules/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/schedules/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/schedules/{id}", new { enabled = true })).StatusCode);
    }

    [Theory]
    [InlineData("""{"minute":0,"action":"pause","target":"global"}""", "hour")]
    [InlineData("""{"hour":24,"minute":0,"action":"pause","target":"global"}""", "hour")]
    [InlineData("""{"hour":1,"minute":60,"action":"pause","target":"global"}""", "minute")]
    [InlineData("""{"hour":1,"minute":0,"days":["funday"],"action":"pause","target":"global"}""", "days")]
    [InlineData("""{"hour":1,"minute":0,"action":"api-0","target":"global"}""", "action")]
    [InlineData("""{"hour":1,"minute":0,"action":"enable","target":"global"}""", "action")]
    [InlineData("""{"hour":1,"minute":0,"action":"sab-limit-99","target":"global"}""", "action")]
    [InlineData("""{"hour":1,"minute":0,"action":"sab-limit-1024","target":"app:sonarr"}""", "target")]
    [InlineData("""{"hour":1,"minute":0,"action":"encode-pause","target":"app:sonarr"}""", "target")]
    [InlineData("""{"hour":1,"minute":0,"action":"pause","target":"app:readarr"}""", "target")]
    [InlineData("""{"hour":1,"minute":0,"action":"pause","target":"instance:5f0c1b8e-0000-4000-8000-000000000000"}""", "target")]
    [InlineData("""{"hour":1,"minute":0,"action":"pause","target":"sonarr-1"}""", "target")]
    public async Task Rejects_invalid_entries(string json, string field)
    {
        var r = await _http.PostAsync("/api/schedules", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal([field], (await Body(r)).GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Empty(await _http.GetFromJsonAsync<JsonElement[]>("/api/schedules") ?? []);
    }

    [Fact]
    public async Task Changing_the_time_lets_the_entry_fire_again_today()
    {
        var s = await Body(await _http.PostAsJsonAsync("/api/schedules", new { hour = 10, minute = 15, action = "pause", target = "global" }));
        await _app.Services.GetRequiredService<Scheduler>().Tick();
        Assert.Single(await _http.GetFromJsonAsync<JsonElement[]>("/api/schedules/history") ?? []);

        var id = s.GetProperty("id").GetGuid();
        var updated = await Body(await _http.PutAsJsonAsync($"/api/schedules/{id}", new { minute = 14 }));
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("last_fired_on").ValueKind);
        await _app.Services.GetRequiredService<Scheduler>().Tick();
        var history = await _http.GetFromJsonAsync<JsonElement[]>("/api/schedules/history");
        Assert.Equal(2, history!.Length);
        Assert.Equal("skipped", history[0].GetProperty("status").GetString()); // no instances yet
    }

    [Fact]
    public async Task Runs_an_entry_now_and_still_at_its_own_time() // SCHED-17
    {
        await CreateInstance();
        var s = await Body(await _http.PostAsJsonAsync("/api/schedules", new { hour = 10, minute = 15, action = "api-5", target = "global" }));
        var url = $"/api/schedules/{s.GetProperty("id").GetGuid()}/run";
        var run = await Body(await _http.PostAsync(url, null));
        Assert.Equal(("success", "Hourly cap set to 5 on TV."), (run.GetProperty("status").GetString(), run.GetProperty("message").GetString()));
        await _app.Services.GetRequiredService<Scheduler>().Tick();
        Assert.Equal(2, (await _http.GetFromJsonAsync<JsonElement[]>("/api/schedules/history"))!.Length);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"/api/schedules/{Guid.NewGuid()}/run", null)).StatusCode);
    }

    [Fact]
    public async Task History_is_newest_first_and_names_the_entry()
    {
        await CreateInstance();
        var s = await Body(await _http.PostAsJsonAsync("/api/schedules", new { hour = 10, minute = 15, action = "api-5", target = "global" }));
        await _app.Services.GetRequiredService<Scheduler>().Tick();
        var run = Assert.Single(await _http.GetFromJsonAsync<JsonElement[]>("/api/schedules/history") ?? []);
        Assert.Equal((s.GetProperty("id").GetGuid(), "api-5", "global", "success", "Hourly cap set to 5 on TV."),
            (run.GetProperty("id").GetGuid(), run.GetProperty("action").GetString(), run.GetProperty("target").GetString(),
             run.GetProperty("status").GetString(), run.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Clearing_a_cap_override_keeps_the_configured_cap()
    {
        var id = await CreateInstance();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            db.Instances.Single(i => i.Id == id).CapOverride = 5;
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/instances/{id}/cap-override")).StatusCode);
        var instance = await _http.GetFromJsonAsync<JsonElement>($"/api/instances/{id}");
        Assert.Equal((JsonValueKind.Null, 20), (instance.GetProperty("cap_override").ValueKind, instance.GetProperty("hourly_cap").GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/instances/{Guid.NewGuid()}/cap-override")).StatusCode);
    }
}
