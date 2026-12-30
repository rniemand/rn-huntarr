using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>
/// The hunt part of a cycle (§6.1 steps 5–7): daily download limit (LIMIT-02), room on the disks (DISK-04), cap gate (HUNT-05), queue gate
/// (HUNT-06), then the app's missing (HUNT-07) and upgrade (HUNT-08) strategies. An error in one step is logged and
/// doesn't stop the next.
/// </summary>
public sealed class HuntStep(
    IServiceScopeFactory scopes, IEnumerable<IHuntStrategy> strategies, TimeProvider clock, Random random, ILogger<HuntStep> log,
    DailyDownloadLimit? dailyLimit = null, Notify.NotifyRules? notify = null, Health.HealthMonitor? health = null)
    : IHuntStep
{
    public async Task<string?> RunAsync(Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        await BackfillLinks(db, instance, client, ct);
        return await Hunt(new HuntContext(db, instance, general, client, clock, random, log, notify), instance, general, client, ct);
    }

    public const int LinkBackfillBatch = 1000;

    /// <summary>
    /// HIST-08: history rows with no link (written before HIST-07, or with no slug at the time) get one looked up,
    /// newest first, up to <see cref="LinkBackfillBatch"/> a cycle. "" marks a row looked up with no result, so it
    /// isn't asked again. A failed lookup is logged and retried next cycle; it never stops the hunt.
    /// </summary>
    private async Task BackfillLinks(HuntarrDb db, Instance instance, ArrClient client, CancellationToken ct)
    {
        if (strategies.FirstOrDefault(s => s.App == instance.App) is not { } strategy) return;
        var rows = db.History.Where(h => h.InstanceId == instance.Id && h.LinkPath == null)
            .OrderByDescending(h => h.Id).Take(LinkBackfillBatch).ToList();
        if (rows.Count == 0) return;
        try
        {
            var links = await strategy.Links(client, rows.Select(r => r.EntityKey).Distinct().ToList(), ct);
            foreach (var row in rows) row.LinkPath = links.GetValueOrDefault(row.EntityKey, "");
            db.SaveChanges();
            log.LogDebug("Filled in {Found} of {Rows} history links", rows.Count(r => r.LinkPath!.Length > 0), rows.Count);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Could not look up history links ({Error}); trying again next cycle", ArrErrors.Describe(e, instance.App));
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private async Task<string?> Hunt(HuntContext hunt, Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct)
    {
        if (dailyLimit is not null && await dailyLimit.Check(general, ct) is { } limited) return limited;

        // DISK-04: with room on another root folder it goes on; before the first health check, and when that fails, nothing is known.
        if (general.DiskSpaceLowGb > 0 && health?.Current.FirstOrDefault(h => h.InstanceId == instance.Id)?.Disks is { Count: > 0 } disks && disks.TrueForAll(d => d.Low))
        {
            log.LogInformation("{Instance}: less than {Limit} GB free on every root folder; not hunting this cycle", instance.Name, general.DiskSpaceLowGb);
            return $"Low disk space (less than {general.DiskSpaceLowGb} GB free); hunting goes on once there is room";
        }

        if (!hunt.CanSendCommand())
        {
            log.LogInformation("{Instance} hourly cap reached {Used} of {Limit}", instance.Name, hunt.CommandsThisHour(), hunt.CapLimit);
            return $"Hourly cap reached ({hunt.CommandsThisHour()} of {hunt.CapLimit})";
        }

        var maxQueue = instance.MaxDownloadQueueSize ?? general.MaxDownloadQueueSize;
        if (maxQueue >= 0)
        {
            try
            {
                var queue = await client.GetQueueSize(ct);
                if (queue >= maxQueue)
                {
                    log.LogInformation("Download queue has {Queue} items (limit {Max}); not hunting this cycle", queue, maxQueue);
                    return $"Queue full ({queue} of {maxQueue})";
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Could not read the download queue ({Error}); hunting anyway", ArrErrors.Describe(e, instance.App));
            }
        }

        if (strategies.FirstOrDefault(s => s.App == instance.App) is not { } strategy)
        {
            log.LogDebug("No hunt strategy for {App} yet", instance.App);
            return null;
        }

        var errors = new List<string>();
        if (instance.MissingCount > 0) await Step("missing", () => strategy.HuntMissing(hunt, ct));
        if (instance.UpgradeCount > 0) await Step("upgrade", () => strategy.HuntUpgrade(hunt, ct));

        var summary = hunt.Commands == 0
            ? "Nothing to search"
            : $"Searched {hunt.MissingItems} missing, {hunt.UpgradeItems} upgrades ({hunt.Commands} commands)";
        return errors.Count == 0 ? summary : $"{summary}; {string.Join("; ", errors)}";

        async Task Step(string name, Func<Task> run)
        {
            try { await run(); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                var message = ArrErrors.Describe(e, instance.App);
                log.LogError(e, "The {Step} hunt failed: {Error}", name, message);
                errors.Add($"{name} hunt failed: {message}");
            }
        }
    }
}
