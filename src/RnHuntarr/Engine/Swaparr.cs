using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>SWAP-02: a queue record reduced to what the decision needs.</summary>
public sealed record QueueItem(long Id, string Name, long Size, string Status, long EtaSeconds, string? ErrorMessage)
{
    public bool MetadataProblem =>
        Status.Contains("metadata", StringComparison.OrdinalIgnoreCase) || ErrorMessage?.Contains("metadata", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>SWAP-03 removed-items key: name + size, so the same release added again is recognised.</summary>
    public string Hash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Name}\n{Size}")));
}

public enum SwapAction { None, Ignore, Grace, Strike, Remove, ReRemove }

public sealed record SwapDecision(SwapAction Action, string? Reason = null);

/// <summary>SWAP-05 thresholds, parsed once per run from the global settings (§5.3).</summary>
public sealed record SwapLimits(int MaxStrikes, TimeSpan MaxDownloadTime, long IgnoreAboveSize)
{
    public static readonly TimeSpan DefaultDownloadTime = TimeSpan.FromHours(2);
    public const long DefaultIgnoreAbove = 25L << 30;

    public static SwapLimits From(SwaparrSettings s) =>
        new(Math.Clamp(s.MaxStrikes, 1, 10), ParseDuration(s.MaxDownloadTime) ?? DefaultDownloadTime, ParseSize(s.IgnoreAboveSize) ?? DefaultIgnoreAbove);

    /// <summary><c>&lt;int&gt;&lt;m|h|d&gt;</c>; null if invalid.</summary>
    public static TimeSpan? ParseDuration(string? text)
    {
        if (text is not { Length: >= 2 } || !long.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0) return null;
        return char.ToLowerInvariant(text[^1]) switch
        {
            'm' => TimeSpan.FromMinutes(n),
            'h' => TimeSpan.FromHours(n),
            'd' => TimeSpan.FromDays(n),
            _ => null,
        };
    }

    /// <summary><c>&lt;number&gt;&lt;B|KB|MB|GB|TB&gt;</c> in binary multiples; null if invalid.</summary>
    public static long? ParseSize(string? text)
    {
        if (text is null) return null;
        var t = text.Trim().ToUpperInvariant();
        var unit = t.Length > 2 && t[^2] is 'K' or 'M' or 'G' or 'T' && t[^1] == 'B' ? t[^2..] : t.EndsWith('B') ? "B" : null;
        if (unit is null || !decimal.TryParse(t[..^unit.Length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return null;
        var shift = unit switch { "KB" => 10, "MB" => 20, "GB" => 30, "TB" => 40, _ => 0 };
        return (long)(n * (1L << shift));
    }
}

/// <summary>
/// §9 Swaparr for one instance: read the whole queue, strike items that look stuck, remove (and blocklist) them after
/// <c>max_strikes</c>, and re-remove a removed release that comes back within 7 days.
/// </summary>
public sealed class Swaparr(HuntarrDb db, TimeProvider clock, ILogger log)
{
    public static readonly TimeSpan QueuedGrace = TimeSpan.FromHours(1);
    public static readonly TimeSpan ReRemoveWithin = TimeSpan.FromDays(7);
    public static readonly TimeSpan KeepRemoved = TimeSpan.FromDays(30);
    private const int PageSize = 100;

    /// <summary>SWAP-05, steps 1–6, for one item. <paramref name="strike"/> is the item's row, if it has one.</summary>
    public static SwapDecision Decide(QueueItem item, SwaparrStrike? strike, bool removedRecently, SwapLimits limits, DateTime now)
    {
        if (removedRecently) return new(SwapAction.ReRemove, "Re-appeared after removal");
        if (item.Size >= limits.IgnoreAboveSize) return new(SwapAction.Ignore, "Larger than the size limit");
        if (item.Status == "delay") return new(SwapAction.Ignore, "Delayed");
        if (item.Status == "queued" && !item.MetadataProblem && (strike?.QueuedSince is not { } since || now - since < QueuedGrace))
            return new(SwapAction.Grace);

        var reason = item.MetadataProblem ? "Metadata"
            : item.EtaSeconds >= limits.MaxDownloadTime.TotalSeconds ? "ETA too long"
            : item.EtaSeconds == 0 && item.Status is not ("queued" or "delay") ? "No progress"
            : null;
        if (reason is null) return new(SwapAction.None);
        return new((strike?.Strikes ?? 0) + 1 >= limits.MaxStrikes ? SwapAction.Remove : SwapAction.Strike, reason);
    }

    /// <summary>Runs once; returns a short summary for the status line, or null when nothing happened.</summary>
    public async Task<string?> RunAsync(Instance instance, SwaparrSettings settings, ArrClient client, CancellationToken ct)
    {
        var limits = SwapLimits.From(settings);
        var items = await FetchQueue(client, instance.App, ct);
        var now = clock.GetUtcNow().UtcDateTime;

        // SWAP-04: forget items that left the queue and removals older than 30 days.
        var ids = items.Select(i => i.Id).ToHashSet();
        var strikes = await db.SwaparrStrikes.Where(s => s.InstanceId == instance.Id).ToListAsync(ct);
        db.SwaparrStrikes.RemoveRange(strikes.Where(s => !ids.Contains(s.QueueId)));
        var byId = strikes.Where(s => ids.Contains(s.QueueId)).ToDictionary(s => s.QueueId);
        var keepAfter = now - KeepRemoved;
        await db.SwaparrRemoved.Where(r => r.InstanceId == instance.Id && r.RemovedAt < keepAfter).ExecuteDeleteAsync(ct);
        var reRemoveAfter = now - ReRemoveWithin;
        var removed = await db.SwaparrRemoved.Where(r => r.InstanceId == instance.Id).ToDictionaryAsync(r => r.Hash, ct);

        int struck = 0, gone = 0;
        foreach (var item in items)
        {
            byId.TryGetValue(item.Id, out var strike);
            if (strike is not null) (strike.Name, strike.Status) = (item.Name, item.Status);
            var hash = item.Hash;
            var recent = removed.TryGetValue(hash, out var previous) && previous.RemovedAt >= reRemoveAfter;
            var decision = Decide(item, strike, recent, limits, now);
            switch (decision.Action)
            {
                case SwapAction.Grace when strike?.QueuedSince is null:
                    Track().QueuedSince = now;
                    log.LogDebug("{Name} is queued; waiting {Minutes} min before judging it", item.Name, QueuedGrace.TotalMinutes);
                    break;
                case SwapAction.Strike:
                    AddStrike();
                    struck++;
                    log.LogInformation("Strike {Strikes} of {Max} for {Name}: {Reason}", strike!.Strikes, limits.MaxStrikes, item.Name, decision.Reason);
                    break;
                case SwapAction.Remove or SwapAction.ReRemove:
                    if (decision.Action == SwapAction.Remove) AddStrike();
                    var verb = decision.Action == SwapAction.Remove ? "Remove" : "Re-remove";
                    if (settings.DryRun) // SWAP-06
                    {
                        log.LogInformation("Would {Verb} {Name} ({Reason}); dry run, nothing deleted", verb, item.Name, decision.Reason);
                        break;
                    }
                    try
                    {
                        await client.Delete($"queue/{item.Id}?removeFromClient={(settings.RemoveFromClient ? "true" : "false")}&blocklist=true", ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        log.LogError("Could not remove {Name}: {Error}", item.Name, ArrErrors.Describe(e, instance.App));
                        break;
                    }
                    log.LogInformation("{Verb}d {Name} ({Reason}); blocklisted", verb, item.Name, decision.Reason);
                    Record(item, hash, previous, decision.Reason!);
                    if (strike is not null) db.SwaparrStrikes.Remove(strike);
                    gone++;
                    break;
            }

            SwaparrStrike Track()
            {
                if (strike is not null) return strike;
                strike = new SwaparrStrike { InstanceId = instance.Id, QueueId = item.Id, Name = item.Name, Status = item.Status };
                db.SwaparrStrikes.Add(strike);
                return byId[item.Id] = strike;
            }

            void AddStrike()
            {
                var s = Track();
                s.Strikes++;
                s.FirstStrikeAt ??= now;
                s.LastStrikeAt = now;
            }
        }
        await db.SaveChangesAsync(ct);
        log.LogDebug("Checked {Count} queue items: {Struck} struck, {Removed} removed", items.Count, struck, gone);
        return struck + gone == 0 ? null : $"Swaparr: {struck} struck, {gone} removed";

        void Record(QueueItem item, string hash, SwaparrRemoved? previous, string reason)
        {
            if (previous is null) db.SwaparrRemoved.Add(removed[hash] = previous = new SwaparrRemoved { InstanceId = instance.Id, Hash = hash });
            (previous.Name, previous.Size, previous.RemovedAt, previous.Reason) = (item.Name, item.Size, now, reason);
            db.History.Add(new HistoryEntry // SWAP-09
            {
                Timestamp = now, DisplayName = item.Name, EntityKey = $"queue:{item.Id}", InstanceId = instance.Id,
                App = "swaparr", Operation = "swaparr_removed", ItemsInCommand = 1,
            });
            var stats = db.Stats.Local.FirstOrDefault(s => s.InstanceId == instance.Id) ?? db.Stats.Find(instance.Id);
            if (stats is null) db.Stats.Add(stats = new InstanceStats { InstanceId = instance.Id });
            stats.SwaparrRemoved++;
        }
    }

    /// <summary>SWAP-01: every queue record, page by page (v3 and paged v1), or the bare list some v1 versions return.</summary>
    public static async Task<List<QueueItem>> FetchQueue(ArrClient client, ArrApp app, CancellationToken ct)
    {
        var include = app switch
        {
            ArrApp.Sonarr => "&includeSeries=true",
            ArrApp.Radarr => "&includeMovie=true",
            _ => "&includeAlbum=true",
        };
        var items = new List<QueueItem>();
        for (var page = 1; ; page++)
        {
            var body = await client.Get<JsonElement>($"queue?page={page}&pageSize={PageSize}{include}", ct);
            if (body.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(body.EnumerateArray().Select(Normalise));
                return items;
            }
            var records = body.GetProperty("records");
            items.AddRange(records.EnumerateArray().Select(Normalise));
            if (records.GetArrayLength() == 0 || items.Count >= body.GetProperty("totalRecords").GetInt32()) return items;
        }
    }

    /// <summary>SWAP-02.</summary>
    public static QueueItem Normalise(JsonElement r)
    {
        string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string? Title(string parent) => r.TryGetProperty(parent, out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "title") : null;

        var name = Title("series") ?? Title("movie") ?? Title("album") ?? Title("book") ?? Str(r, "title") ?? "Unknown";
        var size = r.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? (long)s.GetDouble() : 0;
        var eta = TimeSpan.TryParse(Str(r, "timeleft"), CultureInfo.InvariantCulture, out var left) ? (long)left.TotalSeconds : 0;
        return new QueueItem(r.GetProperty("id").GetInt64(), name, size, (Str(r, "status") ?? "").ToLowerInvariant(), eta, Str(r, "errorMessage"));
    }
}
