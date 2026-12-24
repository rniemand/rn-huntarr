using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Sabnzbd;

namespace RnHuntarr.Health;

/// <summary>HEALTH-02: worst first, so ordering by level puts errors on top.</summary>
public enum HealthLevel { Error, Warning, Notice }

public sealed record HealthIssue(string Source, HealthLevel Level, string Message, string? Link);

/// <summary>HEALTH-01: an instance's last health check. <paramref name="App"/>: sonarr, radarr, lidarr, prowlarr or sabnzbd.
/// <paramref name="Disks"/>: DISK-01, the *arrs' root folders.</summary>
public sealed record InstanceHealth(Guid InstanceId, string App, string Name, string Url, bool Online, DateTimeOffset CheckedAt, string? Error,
    List<HealthIssue> Issues, List<DiskFolder> Disks);

/// <summary>HEALTH-10: what changed at a check. <paramref name="Online"/>: the new state when it changed, else null.</summary>
public sealed record HealthChange(InstanceHealth Health, List<HealthIssue> Appeared, List<HealthIssue> Cleared, bool? Online);

/// <summary>HEALTH-10: raised in process for each change (NOTIFY subscribes).</summary>
public sealed class HealthChanged
{
    public event Action<HealthChange>? Changed;
    public void Publish(HealthChange change) => Changed?.Invoke(change);
}

/// <summary>
/// HEALTH-01: every 5 minutes asks each enabled, configured Sonarr, Radarr, Lidarr, Prowlarr and SABnzbd instance for its
/// own list of problems, and keeps the answers in memory. Woken early when an instance is added or changed.
/// </summary>
public sealed class HealthMonitor(IServiceScopeFactory scopes, ArrClientFactory arr, IHttpClientFactory http, HealthChanged changed,
    SettingsChanged settings, IConfiguration config, TimeProvider clock, BackgroundJobs jobs, ILogger<HealthMonitor> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    /// <summary>HEALTH-03: "Check now" asks the apps at most this often; a sooner call gets the current results.</summary>
    public static readonly TimeSpan CheckNowEvery = TimeSpan.FromSeconds(30);
    /// <summary>Prowlarr is a single settings row, not an instance; this is its id in health results.</summary>
    public static readonly Guid ProwlarrId = new("00000000-0000-0000-0000-00000000b001");

    /// <summary>DISK-01: how old a disk reading may get. Under <see cref="Interval"/>, so each background check reads them; Home's poll and "Check now"
    /// share that one, as the *arrs look through every root folder to answer.</summary>
    public static readonly TimeSpan DisksEvery = TimeSpan.FromMinutes(4);

    /// <param name="Disks">The *arr to ask for its disks (DISK-01); null for the other apps.</param>
    private sealed record Target(Guid Id, string App, string Name, string Url, Func<CancellationToken, Task<List<HealthIssue>>> Fetch,
        ArrClient? Disks = null, int LowGb = 0);

    private readonly ConcurrentDictionary<Guid, InstanceHealth> _results = new();
    private readonly ConcurrentDictionary<Guid, List<HealthIssue>> _known = new(); // the last issues seen while online, for diffs
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, List<DiskFolder> Folders)> _disks = new();
    private readonly ConcurrentDictionary<Guid, (DateOnly Day, Dictionary<string, double?> Paces)> _pace = new(); // DISK-03: of the day last sampled
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Wakeup _wake = new();
    private DateTimeOffset? _checkedNowAt; // the last check "Check now" made; the scheduled ones don't count

    public IReadOnlyList<InstanceHealth> Current =>
        [.. _results.Values.OrderBy(h => h.App, StringComparer.Ordinal).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Asks every instance at the next moment (an instance was added or its connection changed).</summary>
    public void Wake() => _wake.RunNow();

    /// <summary>HEALTH-03: asks every instance now, unless that was done in the last <see cref="CheckNowEvery"/>.</summary>
    public async Task<IReadOnlyList<InstanceHealth>> CheckNow(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // Callers that waited for a check that just ran share its answer.
            if (_checkedNowAt is not { } at || clock.GetUtcNow() - at >= CheckNowEvery)
            {
                await Check(ct);
                _checkedNowAt = clock.GetUtcNow();
            }
        }
        finally { _gate.Release(); }
        return Current;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // HEALTH_BACKGROUND=false leaves only "Check now": the test host sets it, so its fake apps see no unasked calls.
        if (!config.GetValue("HEALTH_BACKGROUND", true)) return;
        settings.Changed += OnSettingsChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _gate.WaitAsync(ct);
                try { await jobs.Run(BackgroundJobs.Health, () => Check(ct), ct); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Checking app health failed"); }
                finally { _gate.Release(); }
                try { await _wake.Wait(Interval, clock, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
        finally { settings.Changed -= OnSettingsChanged; }
    }

    private void OnSettingsChanged(Guid? id)
    {
        if (id is not null) Wake(); // an *arr instance was added, edited or paused; schedules (null) change no connection
    }

    /// <summary>One look at every instance, at most 4 at once. Call under <see cref="_gate"/>.</summary>
    private async Task Check(CancellationToken ct)
    {
        var targets = await Targets(ct);
        foreach (var gone in _results.Keys.Except(targets.Select(t => t.Id)).ToList())
        {
            _results.TryRemove(gone, out _);
            _known.TryRemove(gone, out _);
            _disks.TryRemove(gone, out _);
            _pace.TryRemove(gone, out _);
        }
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (target, token) => Record(target, await Ask(target, token)));
        await Unhide(ct);
        await Sample(ct);
    }

    /// <summary>DISK-03: once a day, writes down what is free and works out how fast it goes.</summary>
    private async Task Sample(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var due = _results.Values.Where(h => h.Disks.Count > 0 && !(_pace.TryGetValue(h.InstanceId, out var p) && p.Day == today)).ToList();
        if (due.Count == 0) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var old = today.AddDays(-DiskSpace.KeepDays);
        await db.DiskSamples.Where(s => s.Day < old).ExecuteDeleteAsync(ct);
        foreach (var h in due)
        {
            var known = await db.DiskSamples.AsNoTracking().Where(s => s.InstanceId == h.InstanceId).ToListAsync(ct);
            var fresh = h.Disks.Where(d => !known.Exists(s => s.Day == today && s.Path == d.Path)).Select(d => new DiskSample { InstanceId = h.InstanceId, Day = today, Path = d.Path, Free = d.Free }).ToList();
            db.DiskSamples.AddRange(fresh);
            await db.SaveChangesAsync(ct);
            var since = today.AddDays(-DiskSpace.PaceDays);
            var paces = known.Concat(fresh).Where(s => s.Day >= since).GroupBy(s => s.Path).ToDictionary(g => g.Key, g => DiskSpace.Pace([.. g.Select(s => (s.Day, s.Free))]));
            _pace[h.InstanceId] = (today, paces);
            _results[h.InstanceId] = h with { Disks = [.. h.Disks.Select(d => DiskSpace.Forecast(d, paces.GetValueOrDefault(d.Path)))] };
        }
    }

    /// <summary>HEALTH-07: an issue that went away is shown again if it comes back, so its hidden row goes with it.</summary>
    private async Task Unhide(CancellationToken ct)
    {
        var online = _results.Values.Where(h => h.Online).ToDictionary(h => h.InstanceId, h => h.Issues.Select(i => Key(i.Source, i.Message)).ToHashSet());
        if (online.Count == 0) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var ids = online.Keys.ToList();
        var gone = (await db.HealthHidden.Where(h => ids.Contains(h.InstanceId)).ToListAsync(ct))
            .Where(h => !online[h.InstanceId].Contains(h.Key)).ToList();
        if (gone.Count == 0) return;
        db.HealthHidden.RemoveRange(gone);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>HEALTH-07: what identifies an issue to hide; a changed message is a new issue.</summary>
    public static string Key(string source, string message) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{source}\n{message}")));

    /// <summary>HEALTH-07: hidden rows of instances that were deleted (daily, from <see cref="DailyPruner"/>).</summary>
    public static Task<int> PruneHidden(HuntarrDb db, CancellationToken ct) =>
        db.HealthHidden.Where(h => h.InstanceId != ProwlarrId
            && !db.Instances.Any(i => i.Id == h.InstanceId && i.DeletedAt == null)
            && !db.SabnzbdInstances.Any(s => s.Id == h.InstanceId)).ExecuteDeleteAsync(ct);

    private async Task<InstanceHealth> Ask(Target target, CancellationToken ct)
    {
        try
        {
            var found = await target.Fetch(ct);
            var disks = target.Disks is null ? [] : await Disks(target, target.Disks, ct);
            var issues = found.Concat(DiskSpace.Issues(disks, target.LowGb))
                .OrderBy(i => i.Level).ThenBy(i => i.Message, StringComparer.OrdinalIgnoreCase).ToList();
            return new(target.Id, target.App, target.Name, target.Url, true, clock.GetUtcNow(), null, issues, disks);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var error = e is SabnzbdException ? e.Message : ArrErrors.Describe(e, Title(target.App)); // HEALTH-09: sanitised
            return new(target.Id, target.App, target.Name, target.Url, false, clock.GetUtcNow(), error, [], []);
        }
    }

    /// <summary>DISK-01: the root folders' disks, read when the last reading is old. When that fails the last one stands, so a low disk isn't
    /// reported as solved; the app itself answered, so it isn't offline.</summary>
    private async Task<List<DiskFolder>> Disks(Target target, ArrClient client, CancellationToken ct)
    {
        var last = _disks.TryGetValue(target.Id, out var d) ? d : (At: DateTimeOffset.MinValue, Folders: []);
        if (clock.GetUtcNow() - last.At >= DisksEvery)
        {
            try { last = (clock.GetUtcNow(), await DiskSpace.Read(client, ct)); }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogDebug(e, "Couldn't read {Instance}'s disk space", target.Name); }
        }
        // marked at every check, so a changed limit counts at once
        last.Folders = DiskSpace.Mark(last.Folders, target.LowGb, d.Folders ?? []);
        _disks[target.Id] = last;
        return _pace.TryGetValue(target.Id, out var pace) ? [.. last.Folders.Select(f => DiskSpace.Forecast(f, pace.Paces.GetValueOrDefault(f.Path)))] : last.Folders;
    }

    private void Record(Target target, InstanceHealth health)
    {
        var before = _results.GetValueOrDefault(target.Id);
        _results[target.Id] = health;
        // HEALTH-09: one log line per outage, not one every 5 minutes.
        if (!health.Online && before?.Online != false) log.LogWarning("Couldn't check {Instance}'s health: {Error}", target.Name, health.Error);
        if (health.Online && before?.Online == false) log.LogInformation("{Instance} answers health checks again", target.Name);
        if (!health.Online)
        {
            if (before is { Online: true }) Publish(new(health, [], [], false));
            return; // while it is down its issues are unknown: nothing appears or clears
        }
        var known = _known.GetValueOrDefault(target.Id);
        _known[target.Id] = health.Issues;
        if (before is null) return; // HEALTH-10: the first result after start-up is no change
        var appeared = known is null ? [] : health.Issues.Where(i => !known.Any(k => Same(i, k))).ToList();
        var cleared = known is null ? [] : known.Where(k => !health.Issues.Any(i => Same(i, k))).ToList();
        bool? online = before.Online ? null : true;
        if (appeared.Count > 0 || cleared.Count > 0 || online is not null) Publish(new(health, appeared, cleared, online));
    }

    private static bool Same(HealthIssue a, HealthIssue b) => a.Source == b.Source && a.Message == b.Message;

    private void Publish(HealthChange change)
    {
        try { changed.Publish(change); }
        catch (Exception e) { log.LogError(e, "A health change handler failed"); }
    }

    private static string Title(string app) => app switch { "sabnzbd" => "SABnzbd", _ => char.ToUpperInvariant(app[0]) + app[1..] };

    private async Task<List<Target>> Targets(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var targets = new List<Target>();
        foreach (var i in await db.Instances.AsNoTracking()
                     .Where(i => i.DeletedAt == null && i.Enabled && i.ApiUrl != "" && i.ApiKey != ""
                         && (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr || i.App == ArrApp.Lidarr)).ToListAsync(ct))
        {
            var client = arr.Create(i, general);
            targets.Add(new(i.Id, i.App.ToString().ToLowerInvariant(), i.Name, i.ApiUrl,
                async t => ArrIssues(await client.Get<JsonElement>("health", t)), client, general.DiskSpaceLowGb));
        }
        if (await db.ProwlarrSettings.AsNoTracking().SingleOrDefaultAsync(ct) is { Enabled: true, ApiUrl.Length: > 0, ApiKey.Length: > 0 } p)
            targets.Add(new(ProwlarrId, "prowlarr", "Prowlarr", p.ApiUrl,
                async t => ArrIssues(await KeyedApi.GetJson(http, $"{p.ApiUrl}/api/v1/health", p.ApiKey, general, clock, t, JsonValueKind.Array))));
        foreach (var s in await db.SabnzbdInstances.AsNoTracking().Where(s => s.Enabled && s.ApiUrl != "" && s.ApiKey != "").ToListAsync(ct))
        {
            var client = SabnzbdClient.Create(http, s, general, clock);
            targets.Add(new(s.Id, "sabnzbd", s.Name, s.ApiUrl, async t => SabIssues(await client.GetWarnings(t))));
        }
        return targets;
    }

    /// <summary>HEALTH-02: an *arr's <c>health</c> answer: <c>[{source, type, message, wikiUrl}]</c>; <c>ok</c> entries dropped.</summary>
    public static List<HealthIssue> ArrIssues(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Array) throw new JsonException("Not a JSON array.");
        var issues = new List<HealthIssue>();
        foreach (var e in json.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            HealthLevel? level = Str(e, "type")?.ToLowerInvariant() switch
            {
                "error" => HealthLevel.Error,
                "warning" => HealthLevel.Warning,
                "notice" => HealthLevel.Notice,
                _ => null, // ok, or unknown
            };
            if (level is null || Str(e, "message") is not { Length: > 0 } message) continue;
            issues.Add(new(Str(e, "source") ?? "", level.Value, message, HttpLink(Str(e, "wikiUrl"))));
        }
        return issues;
    }

    /// <summary>HEALTH-02: SABnzbd's warnings: <c>[{text, type, time}]</c>, or plain strings from older versions.</summary>
    public static List<HealthIssue> SabIssues(List<(string Text, string? Type)> warnings) =>
        [.. warnings.Where(w => w.Text.Length > 0)
            .Select(w => new HealthIssue("SABnzbd", string.Equals(w.Type, "error", StringComparison.OrdinalIgnoreCase) ? HealthLevel.Error : HealthLevel.Warning,
                w.Text, null))];

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? HttpLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? url : null;
}
