using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>CACHE-02: where an answer came from. Live: the *arr, now. Fresh/Stale: the cache, younger/older than the fresh window.
/// Offline: the cache (possibly invalid), because the *arr could not be reached.</summary>
public enum CacheState { Live, Fresh, Stale, Offline }

/// <summary>What a cached read says about where its answer came from, whatever its value.</summary>
public interface ICacheResult
{
    CacheState State { get; }
    TimeSpan Age { get; }
    string? Error { get; }
}

public sealed record CacheResult<T>(T Value, CacheState State, DateTimeOffset FetchedAt, TimeSpan Age, string? Error = null) : ICacheResult
{
    /// <summary>CACHE-02/06: says where the answer came from, in headers, so bodies keep their shape.</summary>
    public void Describe(HttpResponse response) => ArrCache.Describe(response, this);
}

/// <summary>
/// CACHE-01..08: *arr answers kept in the database per instance and key. Rule 1: once an entry is invalidated, nothing
/// fetched before the invalidation is served or stored. Rule 2: only what the *arr said goes in; callers overlay the rest.
/// </summary>
public sealed class ArrCache(IServiceScopeFactory scopes, TimeProvider clock, SearchIndex? search = null, CoverCache? covers = null)
{
    /// <summary>CACHE-08: bump whenever a cached record type changes shape; older rows then read as misses.</summary>
    public const int Shape = 20;
    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TouchEvery = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Fetched(string Json, DateTime At);

    /// <summary>CACHE-02/06: the X-Cache headers for an answer built from several cached reads: the least current one decides
    /// (offline, then stale, then fresh, then live), with the oldest age, so a stale part makes the UI ask again.</summary>
    public static void Describe(HttpResponse response, params ICacheResult[] results)
    {
        if (results.Length == 0) return;
        var worst = results.MaxBy(r => r.State)!;
        response.Headers["X-Cache"] = worst.State.ToString().ToLowerInvariant();
        response.Headers["X-Cache-Age"] = ((long)Math.Max(0, results.Max(r => r.Age).TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (worst.Error is not null) response.Headers["X-Cache-Error"] = Uri.EscapeDataString(worst.Error); // header values must be ASCII
    }

    private readonly ConcurrentDictionary<(Guid, string), Lazy<Task<Fetched>>> _flights = new();
    // Invalidation sequence numbers: a fetch that started before one that covers its key must not store or be joined.
    private long _seq;
    private long _droppedAll;
    private readonly ConcurrentDictionary<Guid, long> _dropped = new();
    private readonly ConcurrentDictionary<(Guid, string), long> _invalidated = new();
    private readonly ConcurrentDictionary<(Guid, string), long> _prefixes = new();

    /// <summary>
    /// The entry for <paramref name="key"/>: from the cache when valid and <paramref name="refresh"/> is false, else from
    /// <paramref name="fetch"/> (shared by concurrent callers, so it gets no request token: it must not use request services).
    /// </summary>
    public async Task<CacheResult<T>> Get<T>(Instance instance, string key, bool refresh, Func<CancellationToken, Task<T>> fetch,
        CancellationToken ct, TimeSpan? freshFor = null)
    {
        if (!refresh && await Load(instance.Id, key, ct) is { Invalid: false } row && Read<T>(row) is { } cached)
        {
            await Touch(row, ct);
            var at = new DateTimeOffset(row.FetchedAt, TimeSpan.Zero);
            var age = clock.GetUtcNow() - at;
            return new(cached, age < (freshFor ?? FreshFor) ? CacheState.Fresh : CacheState.Stale, at, age);
        }
        try
        {
            var fetched = await Flight(instance.Id, key, async () => JsonSerializer.Serialize(await fetch(CancellationToken.None), Json))
                .WaitAsync(ct);
            return new(JsonSerializer.Deserialize<T>(fetched.Json, Json)!, CacheState.Live, new DateTimeOffset(fetched.At, TimeSpan.Zero), TimeSpan.Zero);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && Unreachable(e))
        {
            // CACHE-06: last known data, even if invalid, flagged with the error.
            if (await Load(instance.Id, key, ct) is not { } old || Read<T>(old) is not { } value) throw;
            var at = new DateTimeOffset(old.FetchedAt, TimeSpan.Zero);
            return new(value, CacheState.Offline, at, clock.GetUtcNow() - at, ArrErrors.Describe(e, instance.App));
        }
    }

    /// <summary>CACHE-12: the whole-library lists; when one goes, global search rebuilds its snapshot of that instance.</summary>
    private static readonly string[] ListKeys = ["movies", "series", "artists"];
    private static readonly string[] ItemPrefixes = ["movie/", "series/", "artist/"];

    /// <summary>LIB-70: the shows, movies or artists <paramref name="keys"/> name ("movie/42").</summary>
    private static List<int> Items(string[] keys) =>
        [.. keys.Where(k => ItemPrefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal)))
            .Select(k => int.TryParse(k.AsSpan(k.IndexOf('/') + 1), out var id) ? id : 0).Where(id => id > 0)];

    /// <summary>CACHE-04: the next read of these keys goes to the *arr.</summary>
    public async Task Invalidate(Guid instanceId, params string[] keys)
    {
        var seq = Interlocked.Increment(ref _seq);
        foreach (var key in keys)
        {
            _invalidated[(instanceId, key)] = seq;
            _flights.TryRemove((instanceId, key), out _);
        }
        // CACHE-12: after the write, or a search in between would rebuild from the old rows and keep that.
        try
        {
            await Write(db => db.ArrCache.Where(e => e.InstanceId == instanceId && keys.Contains(e.Key))
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.Invalid, true)));
        }
        finally { if (keys.Any(ListKeys.Contains)) search?.Refresh(instanceId, Items(keys)); }
    }

    /// <summary>CACHE-04: every key starting with <paramref name="prefix"/> ("calendar/").</summary>
    public async Task InvalidatePrefix(Guid instanceId, string prefix)
    {
        _prefixes[(instanceId, prefix)] = Interlocked.Increment(ref _seq);
        foreach (var flight in _flights.Keys.Where(k => k.Item1 == instanceId && k.Item2.StartsWith(prefix, StringComparison.Ordinal)))
            _flights.TryRemove(flight, out _);
        try
        {
            await Write(db => db.ArrCache.Where(e => e.InstanceId == instanceId && e.Key.StartsWith(prefix))
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.Invalid, true)));
        }
        finally { if (ListKeys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal))) search?.Drop(instanceId); } // CACHE-12
    }

    /// <summary>CACHE-10: how long an entry may go unread before the daily prune deletes it.</summary>
    public static readonly TimeSpan KeepUnread = TimeSpan.FromDays(30);
    /// <summary>Calendar ranges repeat little (a month grid each); two days, since <c>ReadAt</c> is written at most daily.</summary>
    public static readonly TimeSpan KeepCalendarUnread = TimeSpan.FromDays(2);

    /// <summary>CACHE-08/10: deletes entries unread for <see cref="KeepUnread"/> (calendar ones sooner) and those of an older shape.</summary>
    public static Task<int> Prune(HuntarrDb db, TimeProvider clock, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (old, oldCalendar) = (now - KeepUnread, now - KeepCalendarUnread);
        return db.ArrCache.Where(e => e.Shape != Shape || e.ReadAt < old || (e.Key.StartsWith("calendar/") && e.ReadAt < oldCalendar))
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>CACHE-08/09: deletes an instance's entries, or every entry when <paramref name="instanceId"/> is null.</summary>
    public async Task Drop(Guid? instanceId)
    {
        var seq = Interlocked.Increment(ref _seq);
        if (instanceId is { } id) _dropped[id] = seq; else Interlocked.Exchange(ref _droppedAll, seq);
        covers?.Drop(instanceId); // LIB-45
        foreach (var flight in _flights.Keys.Where(k => instanceId is null || k.Item1 == instanceId))
            _flights.TryRemove(flight, out _);
        try { await Write(db => db.ArrCache.Where(e => instanceId == null || e.InstanceId == instanceId).ExecuteDeleteAsync()); }
        finally { search?.Drop(instanceId); } // CACHE-12
    }

    private async Task<Fetched> Flight(Guid instanceId, string key, Func<Task<string>> fetch)
    {
        var k = (instanceId, key);
        var mine = new Lazy<Task<Fetched>>(() => Run(instanceId, key, fetch));
        var flight = _flights.GetOrAdd(k, mine);
        // A finished flight not yet removed is an old answer: a new caller (a refresh) must not join it.
        while (flight != mine && flight.IsValueCreated && flight.Value.IsCompleted)
            flight = _flights.TryUpdate(k, mine, flight) ? mine : _flights.GetOrAdd(k, mine);
        var task = flight.Value;
        if (flight == mine) _ = task.ContinueWith(_ => _flights.TryRemove(KeyValuePair.Create(k, flight)), TaskScheduler.Default);
        return await task;
    }

    private async Task<Fetched> Run(Guid instanceId, string key, Func<Task<string>> fetch)
    {
        var started = Interlocked.Read(ref _seq);
        var json = await fetch();
        var at = clock.GetUtcNow().UtcDateTime;
        if (!InvalidatedSince(instanceId, key, started))
            await Write(async db =>
            {
                var row = await db.ArrCache.FindAsync(instanceId, key);
                if (row is null) db.ArrCache.Add(row = new ArrCacheEntry { InstanceId = instanceId, Key = key });
                (row.Json, row.Shape, row.FetchedAt, row.Invalid, row.ReadAt) = (json, Shape, at, false, at);
                return await db.SaveChangesAsync();
            });
        return new(json, at);
    }

    private bool InvalidatedSince(Guid instanceId, string key, long started) =>
        Interlocked.Read(ref _droppedAll) > started
        || _dropped.GetValueOrDefault(instanceId) > started
        || _invalidated.GetValueOrDefault((instanceId, key)) > started
        || _prefixes.Any(p => p.Key.Item1 == instanceId && key.StartsWith(p.Key.Item2, StringComparison.Ordinal) && p.Value > started);

    /// <summary>The *arr couldn't answer (down, timed out, 5xx): worth serving old data. A 4xx (the item is gone) is not.</summary>
    private static bool Unreachable(Exception e) =>
        e is TimeoutException or HttpRequestException { StatusCode: null } or HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError };

    private async Task<ArrCacheEntry?> Load(Guid instanceId, string key, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().ArrCache.AsNoTracking()
            .SingleOrDefaultAsync(e => e.InstanceId == instanceId && e.Key == key && e.Shape == Shape, ct);
    }

    private static T? Read<T>(ArrCacheEntry row)
    {
        try { return JsonSerializer.Deserialize<T>(row.Json, Json); }
        catch (JsonException) { return default; } // unreadable: a miss
    }

    private Task Touch(ArrCacheEntry row, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (now - row.ReadAt < TouchEvery) return Task.CompletedTask;
        return Write(db => db.ArrCache.Where(e => e.InstanceId == row.InstanceId && e.Key == row.Key)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.ReadAt, now), ct));
    }

    private async Task Write(Func<HuntarrDb, Task<int>> write)
    {
        using var scope = scopes.CreateScope();
        await write(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
}
