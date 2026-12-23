using System.Text.Json.Serialization;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

public enum HuntOperation { Missing, Upgrade }

/// <summary>
/// A history line for a command: e.g. "Show - S01E02 - Title" with key "episode:123". HIST-07: <paramref name="Link"/>
/// is the item's page path in the *arr UI (e.g. "/series/firefly"), if known.
/// </summary>
/// <summary><paramref name="Library"/> (LIB-23): the item's page in the library browser, after /{app}/{instance}; only needed
/// where the key alone does not give it (episodes, albums).</summary>
public sealed record HistoryItem(string DisplayName, string EntityKey, string? Link = null, string? Library = null);

/// <summary>Per-app search strategies (§6.3). Each sends its commands through <see cref="HuntContext.Search"/>.</summary>
public interface IHuntStrategy
{
    ArrApp App { get; }
    Task HuntMissing(HuntContext hunt, CancellationToken ct);
    Task HuntUpgrade(HuntContext hunt, CancellationToken ct);

    /// <summary>HIST-08: page paths for history keys this app wrote; keys it can't resolve are left out.</summary>
    Task<Dictionary<string, string>> Links(ArrClient client, IReadOnlyCollection<string> keys, CancellationToken ct) =>
        Task.FromResult(new Dictionary<string, string>());

    /// <summary>UPG-01: every item the upgrade hunt can pick now or in a later cycle (recency is ignored).</summary>
    Task<List<UpgradeItem>> Upgrades(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(new List<UpgradeItem>());

    /// <summary>MISS-01: every item the missing hunt can pick now or in a later cycle (recency is ignored).</summary>
    Task<List<UpgradeItem>> Missing(ArrClient client, Instance instance, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(new List<UpgradeItem>());

    /// <summary>UPG-02 / MISS-02: unmonitors one item (an id from <see cref="Upgrades"/> or <see cref="Missing"/>), so it is no longer hunted.</summary>
    Task Ignore(ArrClient client, int id, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>UPG-01 / MISS-01: one upgrade or missing candidate. <c>Link</c> is a page path on the *arr, like history links (HIST-07).</summary>
/// <summary><paramref name="NotReleased"/> (MISS-01): not out yet (or no date), so the missing hunt skips it while skip_future is on.</summary>
/// <summary><paramref name="Library"/> (LIB-23): the item's page in the library browser, after /{app}/{instance}.
/// <paramref name="Quality"/> (UPG-04): the quality of the file on disk, where the app reports it (Sonarr and Radarr upgrades).
/// <paramref name="Searches"/> (MISS-03): how many times the hunt has searched the item (STATE-01), on the Missing and Upgrades lists.
/// <paramref name="NextSearch"/> (MISS-05): when the hunt may search it next; in the past, or null for never searched: now.
/// <paramref name="Group"/>: the season, show or artist key the list's hunt searches it with, when it does.
/// <paramref name="HuntOff"/>: the list's hunt searches 0 items a cycle, so none of them is ever next.
/// <paramref name="Skipped"/> (STATE-11): the hunts leave it alone.
/// <paramref name="OffTag"/> (HUNT-29): the instance's tag settings leave it out.
/// <paramref name="Failing"/> (STATE-10): how many of its downloads failed in a row, once that is enough to list it as failing.</summary>
public sealed record UpgradeItem(int Id, string Name, DateTimeOffset? Date, string? Link, bool NotReleased = false, string? Library = null,
    string? Quality = null, int? Searches = null, string? Tracks = null, DateTime? NextSearch = null, bool HuntOff = false, int? Failing = null, bool Skipped = false, bool OffTag = false, [property: JsonIgnore] string? Group = null); // Tracks (LIB-39): Lidarr's "downloaded / total" for an album

public static class MissingList
{
    /// <summary>MISS-01: whether the missing hunt skips an item for not being released yet.</summary>
    public static bool NotReleased(Instance instance, DateTimeOffset? date, DateTimeOffset now) => instance.SkipFuture && !(date <= now);
}

/// <summary>HUNT-20/28: filter first, then sample at random; HUNT-30: or take the latest by <c>newest</c>, those without a date last.</summary>
public static class CandidateSelector
{
    public static List<T> Select<T>(IEnumerable<T> candidates, int count, Random random, Func<T, bool> eligible,
        Func<T, DateTimeOffset?>? newest = null)
    {
        if (count <= 0) return [];
        var pool = candidates.Where(eligible).ToArray();
        random.Shuffle(pool);
        return (newest is null ? pool.AsEnumerable() : pool.OrderByDescending(newest)).Take(count).ToList(); // a stable sort: ties stay random
    }
}

/// <summary>
/// One cycle's hunt bookkeeping for one instance: per-item state (§7), the hourly cap (§8.1), history (HIST-01) and
/// stats (STAT-01). Not thread-safe; a cycle is sequential.
/// </summary>
public sealed class HuntContext(
    HuntarrDb db, Instance instance, GeneralSettings general, ArrClient client, TimeProvider clock, Random random, ILogger log,
    Notify.NotifyRules? notify = null)
{
    private HashSet<string>? _recent;
    private HashSet<string>? _skipped;
    private bool _capStopLogged;

    public Instance Instance => instance;
    public GeneralSettings General => general;
    public ArrClient Client => client;
    public Random Random => random;
    public TimeProvider Clock => clock;
    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>Items searched this cycle, by operation, and commands sent.</summary>
    public int MissingItems { get; private set; }
    public int UpgradeItems { get; private set; }
    public int Commands { get; private set; }

    /// <summary>CAP-05.</summary>
    public int CapLimit => instance.CapOverride ?? instance.HourlyCap;

    public DateTime HourStart() => HourStartOf(clock);

    /// <summary>CAP-01: the current local clock hour, as UTC (the key of the hourly_caps bucket).</summary>
    public static DateTime HourStartOf(TimeProvider clock)
    {
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone);
        return new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset).UtcDateTime;
    }

    public int CommandsThisHour()
    {
        var hour = HourStart();
        return db.HourlyCaps.Where(c => c.InstanceId == instance.Id && c.HourStart == hour).Select(c => c.Commands).FirstOrDefault();
    }

    /// <summary>CAP-02: checked before hunting and before every command.</summary>
    public bool CanSendCommand() => CommandsThisHour() < CapLimit;

    /// <summary>STATE-02: searched too recently to search again (<see cref="SearchWait"/>). Keys look like "episode:123".</summary>
    public bool IsRecent(string key)
    {
        if (_recent is null)
        {
            _recent = SearchWait.Waiting(db.SearchedEntities.Where(s => s.InstanceId == instance.Id), general.ResearchAfterHours, clock.GetUtcNow().UtcDateTime)
                .Select(s => s.EntityType + ":" + s.EntityKey).ToHashSet();
        }
        return _recent.Contains(key);
    }

    private HashSet<string> Skips => _skipped ??= db.HuntSkips.Where(s => s.InstanceId == instance.Id)
        .Select(s => s.EntityType + ":" + s.EntityKey).ToHashSet();

    /// <summary>STATE-11: a search that covers a whole season or artist can only take in a skipped item when there is one.</summary>
    public bool HasSkips => Skips.Count > 0;

    /// <summary>STATE-11: the user doesn't want this item searched.</summary>
    public bool IsSkipped(string key) => Skips.Contains(key);

    /// <summary>
    /// HUNT-20/21/22/28, STATE-11: drops skipped, unmonitored (when monitored_only), future or undated (when skip_future, or
    /// <paramref name="skipFuture"/> overrides it) and recently searched candidates, then samples <paramref name="count"/>;
    /// HUNT-30: the latest <paramref name="released"/> with newest_first.
    /// </summary>
    public List<T> Select<T>(IEnumerable<T> candidates, int count, Func<T, string> key,
        Func<T, bool>? monitored = null, Func<T, DateTimeOffset?>? released = null, bool? skipFuture = null)
    {
        var now = Now;
        var dropFuture = released is not null && (skipFuture ?? instance.SkipFuture);
        return CandidateSelector.Select(candidates, count, random, c =>
            (!instance.MonitoredOnly || monitored is null || monitored(c))
            && (!dropFuture || released!(c) is { } date && date <= now)
            && !IsSkipped(key(c)) && !IsRecent(key(c)), instance.NewestFirst && released is not null ? Newest : null);

        DateTimeOffset? Newest(T c) => released(c) is { } date && date <= now ? date : null; // not out yet: after all that are
    }

    /// <summary>HUNT-30: the latest release date among a season's, show's or artist's items that are due, not those still waiting.</summary>
    public DateTimeOffset? LatestDue<T>(IEnumerable<T> items, Func<T, string> key, Func<T, DateTimeOffset?> released)
    {
        var now = Now;
        return items.Where(i => released(i) <= now && !IsSkipped(key(i)) && !IsRecent(key(i))).Max(released);
    }

    /// <summary>
    /// Sends one search command if the cap allows (CAP-02), records it (HUNT-23) and, if asked, waits for it (HUNT-24).
    /// Returns false when the cap is used up: the strategy should stop; the rest waits for the next cycle.
    /// </summary>
    public async Task<bool> Search(HuntOperation op, object command, int items, IReadOnlyCollection<string> searched,
        IReadOnlyCollection<HistoryItem> history, bool wait, CancellationToken ct)
    {
        if (!CanSendCommand())
        {
            if (!_capStopLogged) log.LogInformation("Hourly cap reached ({Limit}); the rest waits for the next cycle", CapLimit);
            _capStopLogged = true;
            return false;
        }
        var id = await client.PostCommand(command, ct);
        RecordCommand(op, items, searched, history);
        log.LogInformation("Searching for {Operation}: {Names}", op == HuntOperation.Missing ? "missing" : "upgrade",
            string.Join(", ", history.Select(h => h.DisplayName)));
        if (wait)
        {
            var outcome = await client.WaitForCommand(id, general.CommandWaitDelay, general.CommandWaitAttempts, ct);
            if (outcome is CommandOutcome.Failed or CommandOutcome.TimedOut)
            {
                log.LogWarning("Search command {Id} {Outcome}", id, outcome);
                notify?.HuntCommandFailed(instance, outcome == CommandOutcome.Failed ? "failed" : "timed out",
                    string.Join(", ", history.Select(h => h.DisplayName))); // NOTIFY-04
            }
            else log.LogDebug("Search command {Id} {Outcome}", id, outcome);
        }
        return true;
    }

    /// <summary>
    /// HUNT-23, in one transaction: mark each key searched (STATE-03), append history, add <paramref name="items"/> to
    /// the hunted/upgraded stat, and count one command (plus its items) in this hour's cap bucket.
    /// </summary>
    public void RecordCommand(HuntOperation op, int items, IReadOnlyCollection<string> searched, IReadOnlyCollection<HistoryItem> history)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var id = instance.Id;
        foreach (var group in searched.Distinct().Select(SplitKey).GroupBy(k => k.Type))
        {
            var keys = group.Select(k => k.Key).ToList();
            var existing = db.SearchedEntities
                .Where(s => s.InstanceId == id && s.EntityType == group.Key && keys.Contains(s.EntityKey))
                .ToDictionary(s => s.EntityKey);
            foreach (var key in keys)
            {
                if (existing.TryGetValue(key, out var row)) (row.LastSearchedAt, row.SearchCount) = (now, row.SearchCount + 1);
                else db.SearchedEntities.Add(new() { InstanceId = id, EntityType = group.Key, EntityKey = key, LastSearchedAt = now, SearchCount = 1 });
            }
        }

        var operation = op == HuntOperation.Missing ? "missing" : "upgrade";
        var app = instance.App.ToString().ToLowerInvariant();
        db.History.AddRange(history.Select(h => new HistoryEntry
        {
            Timestamp = now, DisplayName = h.DisplayName, EntityKey = h.EntityKey, LinkPath = h.Link, LibraryPath = h.Library, InstanceId = id,
            App = app, Operation = operation, ItemsInCommand = items, ResultTracked = true,
        }));

        var stats = db.Stats.Find(id) ?? db.Stats.Add(new() { InstanceId = id }).Entity;
        if (op == HuntOperation.Missing) stats.Hunted += items;
        else stats.Upgraded += items;

        var hour = HourStart();
        var cap = db.HourlyCaps.Find(id, hour) ?? db.HourlyCaps.Add(new() { InstanceId = id, HourStart = hour }).Entity;
        var before = cap.Commands;
        cap.Commands++;
        cap.Items += items;
        if (op == HuntOperation.Upgrade) (cap.UpgradeCommands, cap.UpgradeItems) = (cap.UpgradeCommands + 1, cap.UpgradeItems + items);

        db.SaveChanges();
        db.ChangeTracker.Clear();

        _recent?.UnionWith(searched);
        Commands++;
        if (op == HuntOperation.Missing) MissingItems += items;
        else UpgradeItems += items;

        // CAP-03
        var limit = CapLimit;
        var warnAt = (int)Math.Ceiling(limit * 0.8);
        if (before < warnAt && cap.Commands >= warnAt && cap.Commands < limit)
            log.LogWarning("{Instance} used {Used} of {Limit} search commands this hour (80%)", instance.Name, cap.Commands, limit);
        if (before < limit && cap.Commands >= limit)
            log.LogWarning("{Instance} hourly cap reached {Used} of {Limit}", instance.Name, cap.Commands, limit);
    }

    private static (string Type, string Key) SplitKey(string key)
    {
        var colon = key.IndexOf(':');
        if (colon <= 0 || colon == key.Length - 1) throw new ArgumentException($"Entity key '{key}' must look like 'type:id'.", nameof(key));
        return (key[..colon], key[(colon + 1)..]);
    }
}
