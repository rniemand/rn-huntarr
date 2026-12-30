using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace RnHuntarr.Tests;

/// <summary>ENC-28: the background jobs as the Jobs page shows them.</summary>
public sealed class BackgroundJobsTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
    private readonly TestApp _app;
    private readonly HttpClient _http;
    private readonly BackgroundJobs _jobs;

    public BackgroundJobsTests()
    {
        _app = new TestApp(clock: _clock); // the song job is off in tests, so nothing else runs it
        _http = _app.Api();
        _jobs = _app.Services.GetRequiredService<BackgroundJobs>();
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<JsonNode> Job(string id) =>
        (await _http.GetFromJsonAsync<JsonArray>("/api/system/jobs"))!.Single(j => j!["id"]!.GetValue<string>() == id)!;

    [Fact]
    public async Task Shows_how_the_runs_went()
    {
        var job = await Job("songs");
        Assert.False(job["enabled"]!.GetValue<bool>());
        Assert.Null(job["finished_at"]);

        var work = new TaskCompletionSource();
        var run = _jobs.Run("songs", () => work.Task, default);
        Assert.True((await Job("songs"))["running"]!.GetValue<bool>());
        _clock.Advance(TimeSpan.FromSeconds(5));
        _jobs.Problem("songs", "Lidarr 1: down");
        work.SetResult();
        await run;
        job = await Job("songs");
        Assert.False(job["running"]!.GetValue<bool>());
        Assert.Equal(5, job["seconds"]!.GetValue<double>());
        Assert.True(job["failed"]!.GetValue<bool>());
        Assert.Equal("Lidarr 1: down", job["error"]!.GetValue<string>());
        Assert.Equal(_clock.GetUtcNow().AddMinutes(10), job["next_at"]!.GetValue<DateTimeOffset>());

        await _jobs.Run("songs", () => Task.CompletedTask, default); // a good run keeps the last problem
        job = await Job("songs");
        Assert.False(job["failed"]!.GetValue<bool>());
        Assert.Equal("Lidarr 1: down", job["error"]!.GetValue<string>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => _jobs.Run("songs", () => throw new InvalidOperationException("no"), default));
        Assert.Equal("no", (await Job("songs"))["error"]!.GetValue<string>());

        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _jobs.Run("songs", () => throw new OperationCanceledException(), stop.Token)); // shutting down is no problem
        Assert.False((await Job("songs"))["failed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_jobs_report_their_runs()
    {
        foreach (var id in new[] { "schedules", "history", "notices", "prune" }) // the ones that run in tests
        {
            for (var i = 0; i < 200 && (await Job(id))["finished_at"] is null; i++) await Task.Delay(25);
            var job = await Job(id);
            Assert.NotNull(job["finished_at"]);
            Assert.False(job["failed"]!.GetValue<bool>());
        }
    }

    [Fact] // ENC-46
    public async Task A_run_that_broke_is_tried_again_sooner_and_one_with_a_problem_is_not()
    {
        var day = TimeSpan.FromDays(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _jobs.Run("media_scan", () => throw new InvalidOperationException("no"), default));
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), (await Job("media_scan"))["next_at"]!.GetValue<DateTimeOffset>());
        var wait = _jobs.Wait("media_scan", day, default);
        _clock.Advance(TimeSpan.FromMinutes(14));
        await Task.Delay(50);
        Assert.False(wait.IsCompleted);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await wait.WaitAsync(TimeSpan.FromSeconds(10));

        await _jobs.Run("media_scan", () => { _jobs.Problem("media_scan", "Sonarr: down"); return Task.CompletedTask; }, default);
        Assert.Equal(day, _jobs.Pause("media_scan", day));
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => _jobs.Run("media_scan", () => throw new System.ComponentModel.Win32Exception(2), default)); // no ffprobe
        Assert.Equal(day, _jobs.Pause("media_scan", day));
    }

    [Fact] // ENC-46
    public async Task A_job_can_be_run_now()
    {
        async Task<HttpStatusCode> Run(string id) { using var r = await _http.PostAsync($"/api/system/jobs/{id}/run", null); return r.StatusCode; }
        for (var i = 0; i < 200 && (await Job("prune"))["finished_at"] is null; i++) await Task.Delay(25);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var status = HttpStatusCode.Conflict; // the loop may only just be about to wait
        for (var i = 0; i < 200 && status == HttpStatusCode.Conflict; i++) { status = await Run("prune"); await Task.Delay(25); }
        Assert.Equal(HttpStatusCode.NoContent, status);
        for (var i = 0; i < 200 && (await Job("prune"))["finished_at"]!.GetValue<DateTimeOffset>() != _clock.GetUtcNow(); i++) await Task.Delay(25);
        Assert.Equal(_clock.GetUtcNow(), (await Job("prune"))["finished_at"]!.GetValue<DateTimeOffset>());

        Assert.Equal(HttpStatusCode.Conflict, await Run("songs")); // turned off here
        Assert.Equal(HttpStatusCode.NotFound, await Run("schedules")); // every minute anyway
        Assert.Equal(HttpStatusCode.NotFound, await Run("nothing"));
        using var anyone = await _app.Api(signIn: false).PostAsync("/api/system/jobs/prune/run", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anyone.StatusCode);
    }
}
