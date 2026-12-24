using System.Collections.Concurrent;
using System.Collections.Immutable;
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

/// <summary>Where an answer came from, without the answer.</summary>
public sealed record CacheInfo(CacheState State, TimeSpan Age, string? Error = null) : ICacheResult;

public sealed record CacheResult<T>(T Value, CacheState State, DateTimeOffset FetchedAt, TimeSpan Age, string? Error = null) : ICacheResult
{
    /// <summary>CACHE-02/06: says where the answer came from, in headers, so bodies keep their shape.</summary>
    public void Describe(HttpResponse response) => ArrCache.Describe(response, this);
}

/// <summary>
/// CACHE-01..08: *arr answers kept in the database per instance and key. Rule 1: once an entry is invalidated, nothing
/// fetched before the invalidation is served or stored. Rule 2: only what the *arr said goes in; callers overlay the rest.
/// </summary>
public sealed class ArrCache(IServiceScopeFactory scopes, TimeProvider clock, SearchIndex? search = null, CoverCache? covers = null, Plex.PlexArt? plex = null)
{
    /// <summary>PLEX-09: what callers put over a cached answer (rule 2), so it is at hand wherever one is read.</summary>
    public Plex.PlexArt? Plex => plex;
    /// <summary>CACHE-08: bump whenever a cached record type changes shape; older rows then read as misses.</summary>
    public const int Shape = 26;
    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TouchEvery = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>SCAN-03: a show's or movie's files may have changed (instance, show or movie id): whatever invalidates them here says so too.</summary>
    public event Action<Guid, int>? FilesChanged;
    public void FileChanged(Guid instance, int media) => FilesChanged?.Invoke(instance, media);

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

    private readonly ConcurrentDictionary<(Guid, string), Lazy<Task<Fetched?>>> _flights = new();
    // Invalidation sequence numbers: a fetch that started before one that covers its key must not store or be joined.
    private long _seq;
    private long _droppedAll;
    private readonly ConcurrentDictionary<Guid, long> _dropped = new();
    private readonly ConcurrentDictionary<(Guid, string), long> _invalidated = new();
    private readonly ConcurrentDictionary<(Guid, string), long> _prefixes = new();

    // CACHE-13: for an invalid whole-library list, the only items in it that changed. No entry: anything may have (also after a restart).
    private readonly ConcurrentDictionary<(Guid, string), ImmutableHashSet<int>> _changed = new();
    // Held while a list is stored or invalidated, so its row and what changed in it always agree.
    private readonly SemaphoreSlim _lists = new(1, 1);
    /// <summary>CACHE-13: with more changed items than this, the whole list is read again.</summary>
    public const int MaxChanged = 25;
    private const string PatchFlight = "#changed";
    private static readonly string[] PatchedKeys = ["series", "movies", "artists", "albums"]; // read with GetList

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
            var fetched = await Flight(instance.Id, key, async () =>
                (Fetched?)await Run(instance.Id, key, async () => JsonSerializer.Serialize(await fetch(CancellationToken.None), Json))).WaitAsync(ct);
            return new(JsonSerializer.Deserialize<T>(fetched!.Json, Json)!, CacheState.Live, new DateTimeOffset(fetched.At, TimeSpan.Zero), TimeSpan.Zero);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && Unreachable(e))
        {
            // CACHE-06: last known data, even if invalid, flagged with the error.
            if (await Load(instance.Id, key, ct) is not { } old || Read<T>(old) is not { } value) throw;
            var at = new DateTimeOffset(old.FetchedAt, TimeSpan.Zero);
            return new(value, CacheState.Offline, at, clock.GetUtcNow() - at, ArrErrors.Describe(e, instance.App));
        }
    }

    /// <summary>
    /// CACHE-13: <see cref="Get"/> for a whole-library list. When it is only invalid because of a few items, <paramref name="patch"/> reads
    /// those again and puts them in the stored list, which keeps its age: when that is past the fresh window it is stale, as any other.
    /// </summary>
    public async Task<CacheResult<T>> GetList<T>(Instance instance, string key, bool refresh, Func<CancellationToken, Task<T>> fetch,
        Func<T, IReadOnlySet<int>, Task<T>> patch, CancellationToken ct)
    {
        if (!refresh && _changed.TryGetValue((instance.Id, key), out var changed) && changed.Count <= MaxChanged)
            try
            {
                if (await Flight(instance.Id, key + PatchFlight, () => Patch(instance.Id, key, changed, patch)).WaitAsync(ct) is { } patched)
                {
                    var at = new DateTimeOffset(patched.At, TimeSpan.Zero);
                    var age = clock.GetUtcNow() - at;
                    return new(JsonSerializer.Deserialize<T>(patched.Json, Json)!, age < FreshFor ? CacheState.Fresh : CacheState.Stale, at, age);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { } // then the whole list, which says what's wrong if the *arr is down
        return await Get(instance, key, refresh, fetch, ct);
    }

    private async Task<Fetched?> Patch<T>(Guid instanceId, string key, ImmutableHashSet<int> changed, Func<T, IReadOnlySet<int>, Task<T>> patch)
    {
        var started = Interlocked.Read(ref _seq);
        if (await Load(instanceId, key, CancellationToken.None) is not { Invalid: true } row || Read<T>(row) is not { } old) return null;
        var json = JsonSerializer.Serialize(await patch(old, changed), Json);
        await _lists.WaitAsync();
        try
        {
            if (!InvalidatedSince(instanceId, key, started))
            {
                // Not over a whole list that was read meanwhile.
                await Write(db => db.ArrCache.Where(e => e.InstanceId == instanceId && e.Key == key && e.Invalid && e.FetchedAt == row.FetchedAt)
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.Json, json).SetProperty(e => e.Invalid, false)));
                _changed.TryRemove((instanceId, key), out _);
            }
        }
        finally { _lists.Release(); }
        return new(json, row.FetchedAt);
    }

    /// <summary>CACHE-14: the state of every valid entry whose key starts with <paramref name="prefix"/>, in one query, without what's in them:
    /// a library's track files together can be more than the memory there is.</summary>
    public async Task<Dictionary<string, CacheInfo>> States(Guid instanceId, string prefix, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var valid = db.ArrCache.Where(e => e.InstanceId == instanceId && e.Key.StartsWith(prefix) && e.Shape == Shape && !e.Invalid);
        var rows = await valid.Select(e => new { e.Key, e.FetchedAt, e.ReadAt }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var touch = now.UtcDateTime - TouchEvery;
        if (rows.Exists(r => r.ReadAt <= touch))
            await valid.Where(e => e.ReadAt <= touch).ExecuteUpdateAsync(u => u.SetProperty(e => e.ReadAt, now.UtcDateTime), ct);
        return rows.ToDictionary(r => r.Key, r =>
        {
            var age = now - new DateTimeOffset(r.FetchedAt, TimeSpan.Zero);
            return new CacheInfo(age < FreshFor ? CacheState.Fresh : CacheState.Stale, age);
        });
    }

    /// <summary>CACHE-14: what's in these entries, of those that are valid. For a few dozen at a time.</summary>
    public async Task<Dictionary<string, T>> Values<T>(Guid instanceId, string[] keys, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<HuntarrDb>().ArrCache.AsNoTracking()
            .Where(e => e.InstanceId == instanceId && keys.Contains(e.Key) && e.Shape == Shape && !e.Invalid).ToListAsync(ct);
        var values = new Dictionary<string, T>();
        foreach (var row in rows)
            if (Read<T>(row) is { } value) values[row.Key] = value;
        return values;
    }

    /// <summary>CACHE-12: the whole-library lists; when one goes, global search rebuilds its snapshot of that instance.</summary>
    private static readonly string[] ListKeys = ["movies", "series", "artists"];
    private static readonly string[] ItemPrefixes = ["movie/", "series/", "artist/"];

    /// <summary>LIB-70: the shows, movies or artists <paramref name="keys"/> name ("movie/42").</summary>
    private static List<int> Items(string[] keys) =>
        [.. keys.Where(k => ItemPrefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal)))
            .Select(k => int.TryParse(k.AsSpan(k.IndexOf('/') + 1), out var id) ? id : 0).Where(id => id > 0)];

    /// <summary>CACHE-04: the next read of these keys goes to the *arr.</summary>
    public Task Invalidate(Guid instanceId, params string[] keys) => Invalidate(instanceId, [], [], keys);

    /// <summary>CACHE-04/13: the same, when in <paramref name="lists"/> (keys too) only <paramref name="items"/> changed.</summary>
    public async Task Invalidate(Guid instanceId, IReadOnlyCollection<int> items, string[] lists, string[] keys)
    {
        keys = [.. lists, .. keys];
        // CACHE-12: after the write, or a search in between would rebuild from the old rows and keep that.
        await _lists.WaitAsync();
        try
        {
            var seq = Interlocked.Increment(ref _seq);
            foreach (var key in keys)
            {
                _invalidated[(instanceId, key)] = seq;
                _flights.TryRemove((instanceId, key), out _);
                _flights.TryRemove((instanceId, key + PatchFlight), out _);
                if (!lists.Contains(key)) _changed.TryRemove((instanceId, key), out _);
            }
            foreach (var key in lists)
                if (_changed.TryGetValue((instanceId, key), out var changed)) _changed[(instanceId, key)] = changed.Union(items);
                else if (await Valid(instanceId, key)) _changed[(instanceId, key)] = [.. items];
            await Write(db => db.ArrCache.Where(e => e.InstanceId == instanceId && keys.Contains(e.Key))
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.Invalid, true)));
        }
        finally
        {
            _lists.Release();
            if (keys.Any(ListKeys.Contains)) search?.Refresh(instanceId, Items(keys));
        }
    }

    /// <summary>CACHE-04: every key starting with <paramref name="prefix"/> ("calendar/").</summary>
    public async Task InvalidatePrefix(Guid instanceId, string prefix)
    {
        await _lists.WaitAsync();
        try
        {
            _prefixes[(instanceId, prefix)] = Interlocked.Increment(ref _seq);
            foreach (var flight in _flights.Keys.Where(k => k.Item1 == instanceId && k.Item2.StartsWith(prefix, StringComparison.Ordinal)))
                _flights.TryRemove(flight, out _);
            foreach (var list in _changed.Keys.Where(k => k.Item1 == instanceId && k.Item2.StartsWith(prefix, StringComparison.Ordinal)))
                _changed.TryRemove(list, out _);
            await Write(db => db.ArrCache.Where(e => e.InstanceId == instanceId && e.Key.StartsWith(prefix))
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.Invalid, true)));
        }
        finally
        {
            _lists.Release();
            if (ListKeys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal))) search?.Drop(instanceId); // CACHE-12
        }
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
        covers?.Drop(instanceId); // LIB-45
        await _lists.WaitAsync();
        try
        {
            var seq = Interlocked.Increment(ref _seq);
            if (instanceId is { } id) _dropped[id] = seq; else Interlocked.Exchange(ref _droppedAll, seq);
            foreach (var flight in _flights.Keys.Where(k => instanceId is null || k.Item1 == instanceId))
                _flights.TryRemove(flight, out _);
            foreach (var list in _changed.Keys.Where(k => instanceId is null || k.Item1 == instanceId))
                _changed.TryRemove(list, out _);
            await Write(db => db.ArrCache.Where(e => instanceId == null || e.InstanceId == instanceId).ExecuteDeleteAsync());
        }
        finally
        {
            _lists.Release();
            search?.Drop(instanceId); // CACHE-12
        }
    }

    private async Task<Fetched?> Flight(Guid instanceId, string key, Func<Task<Fetched?>> run)
    {
        var k = (instanceId, key);
        var mine = new Lazy<Task<Fetched?>>(run);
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
        var list = PatchedKeys.Contains(key);
        if (list) await _lists.WaitAsync();
        try
        {
            if (!InvalidatedSince(instanceId, key, started))
            {
                await Store(new(instanceId, key, json, at, started));
                if (list) _changed.TryRemove((instanceId, key), out _);
            }
        }
        finally { if (list) _lists.Release(); }
        return new(json, at);
    }

    /// <summary>Keeps something RnHuntarr worked out from the *arr's answers, as an entry of its own.</summary>
    public Task Put<T>(Guid instanceId, string key, T value) =>
        Store(new(instanceId, key, JsonSerializer.Serialize(value, Json), clock.GetUtcNow().UtcDateTime, long.MaxValue));

    /// <summary>An answer to store; <paramref name="Started"/>: the invalidation number when its fetch began.</summary>
    private sealed record Answer(Guid InstanceId, string Key, string Json, DateTime At, long Started)
    {
        public TaskCompletionSource Stored { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly ConcurrentQueue<Answer> _toStore = new();
    // SQLite takes one writer at a time; MariaDB does several faster than one after the other.
    private readonly Lazy<SemaphoreSlim> _storing = new(() =>
    {
        using var scope = scopes.CreateScope();
        return new(scope.ServiceProvider.GetRequiredService<HuntarrDb>().Database.IsSqlite() ? 1 : 6);
    });
    private const int StoredAtOnce = 25;

    /// <summary>CACHE-16: stores an answer, together with any others waiting for their turn. A tab that reads every show stores hundreds, several at once: a
    /// transaction for each, all wanting the same lock, took longer than asking the *arr.</summary>
    private async Task Store(Answer answer)
    {
        _toStore.Enqueue(answer);
        await _storing.Value.WaitAsync();
        try
        {
            while (!answer.Stored.Task.IsCompleted) // whoever had the lock before may have stored it already
            {
                var batch = new List<Answer>();
                while (batch.Count < StoredAtOnce && _toStore.TryDequeue(out var next)) batch.Add(next);
                if (batch.Count == 0) break; // another writer has it
                try
                {
                    await StoreAll(batch);
                    foreach (var a in batch) a.Stored.SetResult();
                }
                catch (Exception) when (batch.Count > 1)
                {
                    // One that can't be stored mustn't take the others along.
                    foreach (var a in batch)
                        try { await StoreAll([a]); a.Stored.SetResult(); }
                        catch (Exception e) { a.Stored.SetException(e); }
                }
                catch (Exception e) { batch[0].Stored.SetException(e); }
            }
        }
        finally { _storing.Value.Release(); }
        await answer.Stored.Task;
    }

    private async Task StoreAll(List<Answer> answers)
    {
        // Rule 1: not what was invalidated while it waited; and of two answers for one key, the newer.
        var current = answers.Where(a => !InvalidatedSince(a.InstanceId, a.Key, a.Started)).GroupBy(a => (a.InstanceId, a.Key)).Select(g => g.Last()).ToList();
        await Write(async db =>
        {
            await using var all = current.Count > 1 ? await db.Database.BeginTransactionAsync() : null;
            foreach (var a in current)
            {
                // Looked up first: an update that finds no row would send all of a new answer for nothing.
                var row = db.ArrCache.Where(e => e.InstanceId == a.InstanceId && e.Key == a.Key);
                if (!await row.AnyAsync() || await row.ExecuteUpdateAsync(u => u.SetProperty(e => e.Json, a.Json)
                        .SetProperty(e => e.Shape, Shape).SetProperty(e => e.FetchedAt, a.At).SetProperty(e => e.Invalid, false).SetProperty(e => e.ReadAt, a.At)) == 0)
                    db.ArrCache.Add(new() { InstanceId = a.InstanceId, Key = a.Key, Json = a.Json, Shape = Shape, FetchedAt = a.At, ReadAt = a.At });
            }
            var added = await db.SaveChangesAsync();
            if (all is not null) await all.CommitAsync();
            return added;
        });
        // An invalidation during the write may have come too early to find these rows.
        foreach (var a in current.Where(a => InvalidatedSince(a.InstanceId, a.Key, a.Started)))
            await Write(db => db.ArrCache.Where(e => e.InstanceId == a.InstanceId && e.Key == a.Key).ExecuteUpdateAsync(u => u.SetProperty(e => e.Invalid, true)));
    }

    private async Task<bool> Valid(Guid instanceId, string key)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().ArrCache
            .AnyAsync(e => e.InstanceId == instanceId && e.Key == key && e.Shape == Shape && !e.Invalid);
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
