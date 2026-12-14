using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public enum LoopState { Stopped, Idle, Running, Sleeping }

/// <summary>STAT-04 in-memory status of one loop. Immutable; the loop swaps in a new copy.</summary>
public sealed record InstanceStatus(
    LoopState State = LoopState.Idle,
    bool? Online = null,
    string? Version = null,
    string? LastResult = null,
    DateTimeOffset? LastCycleAt = null,
    DateTimeOffset? NextCycleAt = null);

/// <summary>The hunt part of a cycle (HUNT-05..08). Returns a short result for the status line, or null for "OK".</summary>
public interface IHuntStep
{
    Task<string?> RunAsync(Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct);
}

/// <summary>Wakes a waiting loop early: "run now" or "settings changed". Signals that arrive while nobody waits are kept.</summary>
public sealed class Wakeup
{
    private readonly Lock _lock = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _runNow, _settings;

    public void RunNow() { lock (_lock) { _runNow = true; _signal.TrySetResult(); } }

    public void SettingsChanged() { lock (_lock) { _settings = true; _signal.TrySetResult(); } }

    /// <summary>
    /// Waits for a signal or the timeout (null = no timeout). Returns which signals arrived; throws on cancellation.
    /// <paramref name="waiting"/> runs once the timer exists, so a status it publishes means time can now pass.
    /// </summary>
    public async Task<(bool RunNow, bool Settings)> Wait(TimeSpan? timeout, TimeProvider clock, CancellationToken ct, Action? waiting = null)
    {
        Task signal;
        lock (_lock) signal = _signal.Task;
        if (signal.IsCompleted) waiting?.Invoke();
        else
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = timeout is { } t
                ? Task.Delay(t > TimeSpan.Zero ? t : TimeSpan.Zero, clock, cts.Token)
                : Task.Delay(Timeout.Infinite, cts.Token);
            waiting?.Invoke();
            await Task.WhenAny(signal, delay);
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
        }
        lock (_lock)
        {
            var result = (_runNow, _settings);
            (_runNow, _settings) = (false, false);
            if (_signal.Task.IsCompleted) _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return result;
        }
    }
}

/// <summary>
/// HUNT-LOOP (§6.1) for one instance: jitter, then repeatedly reload → pause gate → connection check → hunt →
/// record → interruptible sleep. Exits when the instance is no longer runnable; cancellation stops it (HUNT-27).
/// </summary>
public sealed class InstanceLoop(
    Guid id, ArrApp app, IServiceScopeFactory scopes, ArrClientFactory arr, IHuntStep hunt,
    TimeProvider clock, Random random, ILogger log)
{
    private static readonly TimeSpan ReloadRetry = TimeSpan.FromSeconds(60);
    private volatile InstanceStatus _status = new();

    public Guid Id => id;
    public Wakeup Wake { get; } = new();
    public InstanceStatus Status { get => _status; private set => _status = value; }

    /// <summary>Instances that get a loop (ARCH-03).</summary>
    public static bool IsRunnable(Instance i) =>
        i.DeletedAt is null && i.Enabled && i.ApiUrl.Length > 0 && i.ApiKey.Length > 0 && ArrApps.Supported.Contains(i.App);

    public async Task Run(CancellationToken ct)
    {
        var firstDue = clock.GetUtcNow() + TimeSpan.FromMilliseconds(random.Next(0, 30_001)); // HUNT-14
        DateTimeOffset? lastEnd = null;
        var runNow = false;
        var wasPaused = false;
        try
        {
            while (true)
            {
                var (instance, general) = await Load(ct); // HUNT-01
                if (instance is null) return;
                using var scope = log.BeginAppScope(app.ToString().ToLowerInvariant(), instance.Name);

                // HUNT-11 sleep. Re-planned after every wake, so a new sleep_duration applies straight away (CFG-06, D-16).
                var due = lastEnd + TimeSpan.FromSeconds(instance.SleepDuration) ?? firstDue;
                var now = clock.GetUtcNow();
                if (!runNow && now < due)
                {
                    runNow = (await Wake.Wait(due - now, clock, ct,
                        () => Status = Status with { State = lastEnd is null ? LoopState.Idle : LoopState.Sleeping, NextCycleAt = due })).RunNow;
                    continue;
                }
                runNow = false;

                if (instance.Paused) // HUNT-03: no hunting; wait for resume or a settings change
                {
                    if (!wasPaused) log.LogInformation("Paused; waiting to be resumed");
                    wasPaused = true;
                    Status = Status with { State = LoopState.Idle, NextCycleAt = null };
                    await Wake.Wait(null, clock, ct);
                    continue;
                }
                if (wasPaused) log.LogInformation("Resumed");
                wasPaused = false;

                await Cycle(instance, general, ct);
                lastEnd = clock.GetUtcNow();
            }
        }
        finally
        {
            Status = Status with { State = LoopState.Stopped, NextCycleAt = null };
        }
    }

    private async Task Cycle(Instance instance, GeneralSettings general, CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        Status = Status with { State = LoopState.Running, NextCycleAt = null };
        bool online = false;
        string? version = Status.Version;
        string result;
        try
        {
            var client = arr.Create(instance, general);
            var system = await client.GetSystemStatus(ct); // HUNT-04
            (online, version) = (true, system.Version);
            log.LogDebug("Connected to {App} {Version}", app, version);
            result = await hunt.RunAsync(instance, general, client, ct) ?? "OK";
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            result = ArrErrors.Describe(e, app);
            if (online) log.LogError(e, "Hunt failed: {Result}", result);
            else log.LogWarning("Offline: {Result}", result);
        }

        var next = clock.GetUtcNow() + TimeSpan.FromSeconds(instance.SleepDuration);
        // HUNT-10; NextCycleAt is published by the sleep, once its timer exists
        Status = new InstanceStatus(LoopState.Sleeping, online, version, result, started, null);
        log.LogInformation("Next cycle for {Instance} at {Next:yyyy-MM-dd HH:mm:ss}",
            instance.Name, TimeZoneInfo.ConvertTime(next, clock.LocalTimeZone));
    }

    private async Task<(Instance?, GeneralSettings)> Load(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
                var instance = db.Instances.AsNoTracking().SingleOrDefault(i => i.Id == id);
                var general = db.GeneralSettings.AsNoTracking().Single();
                return (instance is not null && IsRunnable(instance) ? instance : null, general);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError(e, "Could not load settings; retrying in {Seconds} s", ReloadRetry.TotalSeconds);
                await Wake.Wait(ReloadRetry, clock, ct);
            }
        }
    }
}
