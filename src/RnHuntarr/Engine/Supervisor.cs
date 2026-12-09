using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public enum RunNowResult { Started, AlreadyRunning, NotRunning }

/// <summary>
/// ARCH-03: keeps one <see cref="InstanceLoop"/> per runnable instance. Reconciles on every settings change and at
/// least every 15 s, restarts crashed loops with back-off, and stops them all on shutdown (ARCH-06).
/// </summary>
public sealed class Supervisor(
    IServiceScopeFactory scopes, ArrClientFactory arr, IHuntStep hunt, TimeProvider clock, Random random,
    ILoggerFactory logs, SettingsChanged changed) : BackgroundService
{
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(8);

    private sealed class Handle(InstanceLoop loop, Task task, CancellationTokenSource cts, int crashes)
    {
        public InstanceLoop Loop => loop;
        public Task Task => task;
        public CancellationTokenSource Cts => cts;
        public int Crashes { get; set; } = crashes;
        public DateTimeOffset? RestartAt { get; set; }
    }

    private readonly ConcurrentDictionary<Guid, Handle> _loops = new();
    private readonly List<Task> _stopping = [];
    private readonly Wakeup _wake = new();
    private readonly ILogger _log = logs.CreateLogger<Supervisor>();

    public InstanceStatus? StatusOf(Guid id) => _loops.TryGetValue(id, out var h)
        ? h.Task.IsFaulted ? h.Loop.Status with { State = LoopState.Stopped, LastResult = "Loop crashed; restarting" } : h.Loop.Status
        : null;

    /// <summary>RESET-01 / HUNT-13. Pausing is checked by the caller (it lives in the database).</summary>
    public RunNowResult RunNow(Guid id)
    {
        if (!_loops.TryGetValue(id, out var h) || h.Task.IsCompleted) return RunNowResult.NotRunning;
        if (h.Loop.Status.State == LoopState.Running) return RunNowResult.AlreadyRunning;
        h.Loop.Wake.RunNow();
        return RunNowResult.Started;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        changed.Changed += OnSettingsChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { Reconcile(ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { _log.LogError(e, "Supervisor reconcile failed"); }
                await _wake.Wait(ReconcileEvery, clock, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            changed.Changed -= OnSettingsChanged;
            await StopAll();
        }
    }

    private void OnSettingsChanged(Guid? id)
    {
        _wake.SettingsChanged();
        foreach (var h in _loops.Values)
            if (id is null || h.Loop.Id == id) h.Loop.Wake.SettingsChanged();
    }

    private void Reconcile(CancellationToken ct)
    {
        List<(Guid Id, ArrApp App)> wanted;
        using (var scope = scopes.CreateScope())
            wanted = scope.ServiceProvider.GetRequiredService<HuntarrDb>().Instances.AsNoTracking()
                .Where(i => i.DeletedAt == null && i.Enabled && i.ApiUrl != "" && i.ApiKey != "")
                .Select(i => new { i.Id, i.App }).AsEnumerable().Where(i => ArrApps.Supported.Contains(i.App)).Select(i => (i.Id, i.App)).ToList();

        foreach (var (id, h) in _loops)
        {
            if (wanted.Any(w => w.Id == id)) continue;
            h.Cts.Cancel();
            _loops.TryRemove(id, out _);
            _stopping.Add(h.Task);
            _log.LogInformation("Stopped loop for instance {Id}", id);
        }
        _stopping.RemoveAll(t => t.IsCompleted);

        var now = clock.GetUtcNow();
        foreach (var (id, app) in wanted)
        {
            var crashes = 0;
            if (_loops.TryGetValue(id, out var h))
            {
                if (!h.Task.IsCompleted) continue;
                crashes = h.Crashes;
                if (h.Task.IsFaulted)
                {
                    if (h.RestartAt is null)
                    {
                        h.Crashes = ++crashes;
                        h.RestartAt = now + Backoff(crashes);
                        _log.LogError(h.Task.Exception, "Loop for instance {Id} crashed; restarting at {At}", id, h.RestartAt);
                    }
                    if (now < h.RestartAt) continue;
                }
            }
            Start(id, app, crashes, ct);
        }
    }

    private static TimeSpan Backoff(int crashes) =>
        TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(crashes - 1, 10))));

    private void Start(Guid id, ArrApp app, int crashes, CancellationToken ct)
    {
        var loop = new InstanceLoop(id, app, scopes, arr, hunt, clock, random, logs.CreateLogger<InstanceLoop>());
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loops[id] = new Handle(loop, Task.Run(() => loop.Run(cts.Token), CancellationToken.None), cts, crashes);
        _log.LogDebug("Started loop for instance {Id}", id);
    }

    private async Task StopAll()
    {
        var tasks = _loops.Values.Select(h => { h.Cts.Cancel(); return h.Task; }).Concat(_stopping).ToArray();
        try
        {
            await Task.WhenAll(tasks).WaitAsync(ShutdownWait); // real time: Docker's 10 s window
        }
        catch (TimeoutException) { _log.LogWarning("Some loops did not stop within {Seconds} s", ShutdownWait.TotalSeconds); }
        catch (Exception) { /* cancelled or crashed loops; nothing left to do */ }
    }
}
