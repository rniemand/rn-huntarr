using RnHuntarr.Data;

namespace RnHuntarr.Sabnzbd;

/// <summary><paramref name="At"/> is Unix time in ms; <paramref name="Kb"/> (KB/s) is null where SABnzbd couldn't be read.</summary>
public sealed record SabnzbdSpeedSample(long At, double? Kb);

/// <summary>
/// SAB-15: the last 5 minutes of download speed, per instance. The Home card's own queue reads fill it; while nobody has
/// the card open this reads on at nearly the same pace for <see cref="KeepFor"/>, so the graph has no hole. Then it stops and
/// forgets (OPS-04: idle stays idle).
/// </summary>
public sealed class SabnzbdSpeedHistory(IServiceScopeFactory scopes, IHttpClientFactory http, IConfiguration config, TimeProvider clock,
    ILogger<SabnzbdSpeedHistory> log) : BackgroundService
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    private sealed class Entry
    {
        public readonly List<SabnzbdSpeedSample> Samples = [];
        public DateTimeOffset Viewed, Read;
        public TimeSpan Every;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];

    /// <summary>The card read the queue (<paramref name="queue"/> is null when that failed): keeps its speed and returns the history.</summary>
    public IReadOnlyList<SabnzbdSpeedSample> Viewed(Guid id, SabnzbdQueue? queue, int everySeconds)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new();
            entry.Viewed = clock.GetUtcNow();
            entry.Every = TimeSpan.FromSeconds(everySeconds);
            Add(entry, queue);
            return [.. entry.Samples];
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As HEALTH_BACKGROUND: the test host turns this off, so its fake SABnzbd sees no unasked calls.
        if (!config.GetValue("SABNZBD_SPEED_BACKGROUND", true)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        var down = false;
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await Sample(ct);
                down = false;
            }
            catch (Exception e) when (DatabaseOutage.Is(e) && down) { } // DB-14: logged once, not every second
            catch (Exception e) when (e is not OperationCanceledException)
            {
                down = DatabaseOutage.Is(e);
                log.LogError(e, "Reading SABnzbd's download speed failed");
            }
        }
    }

    /// <summary>Reads the speed of each remembered instance the card hasn't read lately.</summary>
    public async Task Sample(CancellationToken ct)
    {
        List<Guid> due;
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            foreach (var (id, _) in _entries.Where(e => now - e.Value.Viewed > KeepFor).ToList()) _entries.Remove(id);
            // A second's grace, so an open card's reads come first and nothing is read twice.
            due = [.. _entries.Where(e => now - e.Value.Read > e.Value.Every + TimeSpan.FromSeconds(1)).Select(e => e.Key)];
        }
        if (due.Count == 0) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        foreach (var id in due)
        {
            if (await db.SabnzbdInstances.FindAsync([id], ct) is not { Enabled: true, HasApiKey: true, ApiUrl.Length: > 0 } instance)
            {
                lock (_gate) _entries.Remove(id);
                continue;
            }
            SabnzbdQueue? queue = null;
            try { queue = await SabnzbdClient.Create(http, instance, db.GeneralSettings.Single(), clock).GetQueue(1, 1, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { } // offline: a break in the line; the card says why
            lock (_gate) if (_entries.TryGetValue(id, out var entry)) Add(entry, queue);
        }
    }

    private void Add(Entry entry, SabnzbdQueue? queue)
    {
        entry.Read = clock.GetUtcNow();
        entry.Samples.Add(new(entry.Read.ToUnixTimeMilliseconds(), queue is null ? null : queue.Paused ? 0 : queue.KbPerSec));
        var oldest = (entry.Read - Window).ToUnixTimeMilliseconds();
        entry.Samples.RemoveAll(s => s.At < oldest);
    }
}
