using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>Supervisor + instance loops on fake time against a fake *arr (S06).</summary>
public sealed class EngineTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const int Jitter = 10_000;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
    private readonly RecordingHunt _hunt = new();
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private Func<int> _jitter = () => Jitter;

    public EngineTests()
    {
        _app = new TestApp(s => s.Replace(ServiceDescriptor.Singleton<IHuntStep>(_hunt)), _clock, () => _jitter());
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "system/status" ? Json(Fixture("sonarr/system-status.json")) : Status(HttpStatusCode.NotFound));
        _http = _app.Api();
    }

    private Supervisor Supervisor => _app.Services.GetRequiredService<Supervisor>();
    private int Probes => _app.Arr.Requests.Count(r => r.Url.EndsWith("/system/status"));
    private InstanceStatus? StatusOf(Guid id) => Supervisor.StatusOf(id);

    /// <summary>Waits (real time, max 5 s) for <paramref name="condition"/>, advancing the fake clock by <paramref name="step"/> each poll.</summary>
    private async Task Until(Func<bool> condition, string because, TimeSpan? step = null)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5)) Assert.Fail($"Timed out waiting: {because}");
            if (step is { } s) _clock.Advance(s);
            await Task.Delay(10);
        }
    }

    /// <summary>Gives background work a moment to (not) happen.</summary>
    private static Task Settle() => Task.Delay(100);

    private async Task<Guid> Create(object body)
    {
        using var res = await _http.PostAsJsonAsync("/api/apps/sonarr/instances", body);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
    }

    private Task<Guid> CreateRunnable(int sleep = 900) => Create(new { api_url = "http://sonarr:8989", api_key = Key, sleep_duration = sleep });

    private async Task<Guid> CreateAndRunFirstCycle(int sleep = 900)
    {
        var id = await CreateRunnable(sleep);
        await Until(() => StatusOf(id) is { NextCycleAt: not null }, "loop started");
        _clock.Advance(TimeSpan.FromMilliseconds(Jitter));
        await Until(() => StatusOf(id) is { State: LoopState.Sleeping, NextCycleAt: not null }, "first cycle done"); // the sleep's timer exists
        return id;
    }

    private async Task<HttpResponseMessage> Post(string url) => await _http.PostAsync(url, null);

    [Fact]
    public async Task First_cycle_runs_after_jitter_and_status_is_reported()
    {
        var id = await CreateRunnable();
        await Until(() => StatusOf(id) is { State: LoopState.Idle, NextCycleAt: not null }, "loop started");
        var start = _clock.GetUtcNow();
        Assert.Equal(start.AddMilliseconds(Jitter), StatusOf(id)!.NextCycleAt);

        _clock.Advance(TimeSpan.FromMilliseconds(Jitter - 1));
        await Settle();
        Assert.Equal(0, Probes); // HUNT-14

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await Until(() => StatusOf(id) is { State: LoopState.Sleeping, NextCycleAt: not null }, "cycle done");
        Assert.Equal(1, Probes);
        Assert.Equal(1, _hunt.Calls);

        var status = await _http.GetFromJsonAsync<JsonArray>("/api/status");
        var row = Assert.Single(status!)!.AsObject();
        Assert.Equal("sleeping", row["state"]!.GetValue<string>());
        Assert.True(row["online"]!.GetValue<bool>());
        Assert.Equal("4.0.14.2939", row["version"]!.GetValue<string>());
        Assert.Equal("OK", row["last_result"]!.GetValue<string>());
        Assert.StartsWith("http", row["api_url"]!.GetValue<string>()); // the Home Open link
        Assert.Equal(start.AddMilliseconds(Jitter).AddSeconds(900), row["next_cycle_at"]!.GetValue<DateTimeOffset>());
    }

    [Fact]
    public async Task Loops_follow_enable_disable_delete_and_missing_key()
    {
        var id = await Create(new { api_url = "http://sonarr:8989" }); // no key: no loop
        await Settle();
        Assert.Null(StatusOf(id));

        await _http.PutAsJsonAsync($"/api/instances/{id}", new { api_key = Key });
        await Until(() => StatusOf(id) is { State: not LoopState.Stopped }, "started when the key was added");

        await _http.PutAsJsonAsync($"/api/instances/{id}", new { enabled = false });
        await Until(() => StatusOf(id) is null, "stopped when disabled");

        await _http.PutAsJsonAsync($"/api/instances/{id}", new { enabled = true });
        await Until(() => StatusOf(id) is not null, "started when re-enabled");

        await _http.DeleteAsync($"/api/instances/{id}");
        await Until(() => StatusOf(id) is null, "stopped when deleted");
        _clock.Advance(TimeSpan.FromHours(1));
        await Settle();
        Assert.Equal(0, Probes);
    }

    [Fact]
    public async Task Run_now_wakes_a_sleeping_loop_and_is_a_no_op_mid_cycle()
    {
        var id = await CreateAndRunFirstCycle();

        var gate = new TaskCompletionSource();
        _hunt.Block = gate.Task;
        using (var res = await Post($"/api/run-now/instance/{id}"))
            Assert.Equal("started", (await res.Content.ReadFromJsonAsync<JsonObject>())!["result"]!.GetValue<string>());
        await Until(() => _hunt.Calls == 2, "woken without advancing the clock");
        Assert.Equal(2, Probes);

        using (var res = await Post($"/api/run-now/instance/{id}"))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("already_running", (await res.Content.ReadFromJsonAsync<JsonObject>())!["result"]!.GetValue<string>());
        }
        gate.SetResult();
        await Until(() => StatusOf(id) is { State: LoopState.Sleeping }, "cycle finished");
        await Settle();
        Assert.Equal(2, Probes);
    }

    [Fact]
    public async Task Run_now_for_an_app_covers_its_enabled_instances()
    {
        var a = await CreateAndRunFirstCycle();
        var b = await Create(new { api_url = "http://other:8989", api_key = Key });
        await Post($"/api/instances/{b}/pause");
        await Create(new { api_url = "http://off:8989", api_key = Key, enabled = false });

        var results = await (await Post("/api/run-now/sonarr")).Content.ReadFromJsonAsync<JsonArray>();
        Assert.Equal([(b, "paused"), (a, "started")],
            results!.Select(r => (r!["instance_id"]!.GetValue<Guid>(), r["result"]!.GetValue<string>())).OrderBy(r => r.Item2));
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/api/run-now/whisparr")).StatusCode);
    }

    [Fact]
    public async Task Paused_instance_idles_rejects_run_now_and_resumes()
    {
        var id = await CreateAndRunFirstCycle();
        Assert.Equal(HttpStatusCode.NoContent, (await Post($"/api/instances/{id}/pause")).StatusCode);

        using (var res = await Post($"/api/run-now/instance/{id}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode); // HUNT-13
            Assert.Equal("paused", (await res.Content.ReadFromJsonAsync<JsonObject>())!["result"]!.GetValue<string>());
        }

        _clock.Advance(TimeSpan.FromSeconds(900));
        await Until(() => StatusOf(id) is { State: LoopState.Idle, NextCycleAt: null }, "idle at the pause gate");
        _clock.Advance(TimeSpan.FromHours(2));
        await Settle();
        Assert.Equal(1, Probes); // HUNT-03: no cycles while paused

        Assert.Equal(HttpStatusCode.NoContent, (await Post($"/api/instances/{id}/resume")).StatusCode);
        await Until(() => Probes == 2, "resumed loop runs its overdue cycle");
    }

    [Fact] // HOME-16
    public async Task Pausing_all_hunting_stops_every_instance_until_resumed()
    {
        var a = await CreateAndRunFirstCycle();
        var off = await Create(new { api_url = "http://off:8989", api_key = Key, enabled = false });
        async Task<List<(Guid, bool Paused, bool Enabled)>> Flags() => (await _http.GetFromJsonAsync<JsonArray>("/api/status"))!
            .Select(i => (i!["instance_id"]!.GetValue<Guid>(), i["paused"]!.GetValue<bool>(), i["enabled"]!.GetValue<bool>())).ToList();

        Assert.Equal(HttpStatusCode.NoContent, (await Post("/api/hunting/pause")).StatusCode);
        Assert.Equal(new HashSet<(Guid, bool, bool)> { (a, true, true), (off, true, false) }, (await Flags()).ToHashSet());
        _clock.Advance(TimeSpan.FromSeconds(900));
        await Until(() => StatusOf(a) is { State: LoopState.Idle, NextCycleAt: null }, "idle at the pause gate");
        Assert.Equal(1, Probes);

        Assert.Equal(HttpStatusCode.NoContent, (await Post("/api/hunting/resume")).StatusCode);
        await Until(() => Probes == 2, "resumed loop runs its overdue cycle");
        Assert.Equal(new HashSet<(Guid, bool, bool)> { (a, false, true), (off, false, false) }, (await Flags()).ToHashSet()); // SCHED-05: still disabled
    }

    [Fact] // HOME-25
    public async Task Pausing_for_a_while_ends_by_itself_and_leaves_what_was_paused_by_hand()
    {
        var a = await CreateAndRunFirstCycle();
        var held = await Create(new { api_url = "http://held:8989", api_key = Key, enabled = false });
        await Post($"/api/instances/{held}/pause");
        async Task<Dictionary<Guid, (bool, DateTime?)>> Flags() => (await _http.GetFromJsonAsync<JsonArray>("/api/status"))!
            .ToDictionary(i => i!["instance_id"]!.GetValue<Guid>(), i => (i!["paused"]!.GetValue<bool>(), i["paused_until"]?.GetValue<DateTime>().ToUniversalTime()));

        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/api/hunting/pause?hours=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post("/api/hunting/pause?hours=3")).StatusCode);
        var flags = await Flags();
        Assert.Equal((true, _clock.GetUtcNow().UtcDateTime.AddHours(3)), flags[a]);
        Assert.Equal((true, (DateTime?)null), flags[held]);

        var scheduler = _app.Services.GetRequiredService<Scheduler>();
        _clock.Advance(TimeSpan.FromHours(3) - TimeSpan.FromMinutes(2));
        await scheduler.Tick();
        Assert.True((await Flags())[a].Item1);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await scheduler.Tick();
        flags = await Flags();
        Assert.Equal((false, (DateTime?)null), flags[a]);
        Assert.True(flags[held].Item1);

        await Post("/api/hunting/pause?hours=1"); // and then for good
        await Post("/api/hunting/pause");
        _clock.Advance(TimeSpan.FromHours(2));
        await scheduler.Tick();
        Assert.Equal((true, (DateTime?)null), (await Flags())[a]);
    }

    [Fact] // HOME-30
    public async Task Pausing_one_instance_for_a_while_leaves_the_others_and_ends_by_itself()
    {
        var a = await CreateAndRunFirstCycle();
        var other = await Create(new { api_url = "http://other:8989", api_key = Key, enabled = false });
        async Task<(bool, DateTime?)> Of(Guid id) => (await _http.GetFromJsonAsync<JsonArray>("/api/status"))!.Where(i => i!["instance_id"]!.GetValue<Guid>() == id)
            .Select(i => (i!["paused"]!.GetValue<bool>(), i["paused_until"]?.GetValue<DateTime>().ToUniversalTime())).Single();

        Assert.Equal(HttpStatusCode.BadRequest, (await Post($"/api/instances/{a}/pause?hours=169")).StatusCode);
        Assert.Equal((false, (DateTime?)null), await Of(a));
        await Post($"/api/instances/{a}/pause"); // for good, and then not
        Assert.Equal(HttpStatusCode.NoContent, (await Post($"/api/instances/{a}/pause?hours=2")).StatusCode);
        Assert.Equal((true, _clock.GetUtcNow().UtcDateTime.AddHours(2)), await Of(a));
        Assert.Equal((false, (DateTime?)null), await Of(other));

        _clock.Advance(TimeSpan.FromHours(2));
        await _app.Services.GetRequiredService<Scheduler>().Tick();
        Assert.Equal((false, (DateTime?)null), await Of(a));
    }

    [Fact]
    public async Task Offline_instance_is_reported_and_retried_next_cycle()
    {
        _app.Arr.Respond = (_, _) => Task.FromResult(Status(HttpStatusCode.Unauthorized));
        var id = await CreateAndRunFirstCycle(sleep: 60);

        var status = StatusOf(id)!;
        Assert.False(status.Online);
        Assert.Equal("Unauthorized (401): the API key is wrong.", status.LastResult);
        Assert.Equal(0, _hunt.Calls); // HUNT-04: no hunt when the check fails

        _clock.Advance(TimeSpan.FromSeconds(60));
        await Until(() => Probes == 2, "retried next cycle");
    }

    [Fact]
    public async Task Hunt_errors_are_reported_but_keep_the_instance_online()
    {
        _hunt.Throw = new HttpRequestException("boom", null, HttpStatusCode.InternalServerError);
        var id = await CreateAndRunFirstCycle();
        Assert.Equal((true, "Sonarr returned a server error (500)."), (StatusOf(id)!.Online, StatusOf(id)!.LastResult));
    }

    [Fact]
    public async Task Settings_change_replans_the_sleep_without_hunting()
    {
        var id = await CreateAndRunFirstCycle();
        var lastCycle = StatusOf(id)!.LastCycleAt!.Value;

        await _http.PutAsJsonAsync($"/api/instances/{id}", new { sleep_duration = 60 });
        await Until(() => StatusOf(id)?.NextCycleAt == lastCycle.AddSeconds(60), "next cycle re-planned"); // CFG-06, D-16
        Assert.Equal(1, Probes);

        _clock.Advance(TimeSpan.FromSeconds(60));
        await Until(() => Probes == 2, "cycle at the new time");
    }

    [Fact]
    public async Task Crashed_loop_is_restarted_with_back_off()
    {
        var calls = 0;
        _jitter = () => ++calls == 1 ? throw new InvalidOperationException("crash") : 0;
        var id = await CreateRunnable();
        await Until(() => StatusOf(id) is { LastResult: "Loop crashed; restarting" }, "crash seen");

        await Until(() => Probes == 1, "restarted after back-off", TimeSpan.FromSeconds(5));
        Assert.True(_clock.GetUtcNow() - new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero) >= TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Shutdown_cancels_in_flight_requests_quickly()
    {
        var cancelled = new TaskCompletionSource();
        _app.Arr.Respond = async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
            return Status(HttpStatusCode.OK);
        };
        var id = await CreateRunnable();
        await Until(() => StatusOf(id) is { NextCycleAt: not null }, "loop started");
        _clock.Advance(TimeSpan.FromMilliseconds(Jitter));
        await Until(() => StatusOf(id) is { State: LoopState.Running }, "request in flight");

        var sw = Stopwatch.StartNew();
        var disposing = _app.DisposeAsync(); // stops the host (ARCH-06), then drops the test's database
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"cancelling took {sw.Elapsed}");
        await disposing;
    }

    [Fact]
    public async Task Unknown_instance_is_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Post($"/api/run-now/instance/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post($"/api/instances/{Guid.NewGuid()}/pause")).StatusCode);
    }

    [Fact]
    public async Task Disabled_or_keyless_instances_show_as_stopped()
    {
        await Create(new { api_url = "http://sonarr:8989" });
        var row = Assert.Single((await _http.GetFromJsonAsync<JsonArray>("/api/status"))!)!;
        Assert.Equal("stopped", row["state"]!.GetValue<string>());
        Assert.Null(row["online"]);
    }

    public Task InitializeAsync() => Task.CompletedTask;


    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class RecordingHunt : IHuntStep
    {
        private int _calls;
        public int Calls => _calls;
        public Task? Block { get; set; }
        public Exception? Throw { get; set; }

        public async Task<string?> RunAsync(Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            if (Block is { } b) { Block = null; await b.WaitAsync(ct); }
            if (Throw is { } e) throw e;
            return null;
        }
    }
}
