using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>
/// Daily clean-up, at start-up and then every 24 h: history past <c>history_retention_days</c> (HIST-05) and
/// searched-item rows that no longer affect selection (STATE-07), and library cache entries nobody reads (CACHE-10), and originals kept long enough (SUBS-20).
/// </summary>
public sealed class DailyPruner(IServiceScopeFactory scopes, TimeProvider clock, BackgroundJobs jobs, ILogger<DailyPruner> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    public static readonly TimeSpan StateGrace = TimeSpan.FromDays(30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await jobs.Run(BackgroundJobs.Prune, () => Prune(ct), ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Daily prune failed; trying again soon");
            }
            try { await jobs.Wait(BackgroundJobs.Prune, Interval, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task Prune(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var (history, state, cache) = (await PruneHistory(db, clock, ct), await PruneState(db, clock, ct), await Arr.ArrCache.Prune(db, clock, ct));
        var (seen, issued) = (clock.GetUtcNow().UtcDateTime - Auth.Sliding, clock.GetUtcNow().UtcDateTime - Auth.Absolute);
        await db.UserSessions.Where(s => s.LastSeenAt < seen || s.CreatedAt < issued || !db.Users.Any(u => u.Id == s.UserId && u.SecurityStamp == s.Stamp)).ExecuteDeleteAsync(ct); // AUTH-08
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Invitations.Where(i => i.ExpiresAt <= now).ExecuteDeleteAsync(ct); // USERS-39
        var told = clock.GetUtcNow().UtcDateTime.AddDays(-Notify.Inbox.KeepDays);
        await db.InboxMessages.Where(m => m.CreatedAt < told).ExecuteDeleteAsync(ct); // NOTIFY-23
        var days = ScreenTime.Day(clock).AddDays(-7);
        await db.ScreenDays.Where(d => d.Day < days).ExecuteDeleteAsync(ct); // USERS-38
        var hidden = await Health.HealthMonitor.PruneHidden(db, ct);
        if (await Subtitles.TrackRemover.Prune(db, clock, log, ct) is > 0 and var originals) log.LogInformation("Deleted {Count} originals of files whose audio or subtitles were removed", originals); // SUBS-20
        if (history + state + cache + hidden > 0)
            log.LogInformation("Pruned {History} history entries, {State} searched-item rows, {Cache} library cache entries and {Hidden} hidden health issues",
                history, state, cache, hidden);
    }

    public static async Task<int> PruneHistory(HuntarrDb db, TimeProvider clock, CancellationToken ct = default)
    {
        var days = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).HistoryRetentionDays;
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-days);
        return await db.History.Where(h => h.Timestamp < cutoff).ExecuteDeleteAsync(ct);
    }

    /// <summary>STATE-07: rows past the longest wait and 30 days more: pruned sooner, a hopeless item would start from the bottom again.</summary>
    public static async Task<int> PruneState(HuntarrDb db, TimeProvider clock, CancellationToken ct = default)
    {
        var hours = (await db.GeneralSettings.AsNoTracking().SingleAsync(ct)).ResearchAfterHours;
        var cutoff = (clock.GetUtcNow() - TimeSpan.FromHours(hours) * Engine.SearchWait.MaxFactor - StateGrace).UtcDateTime;
        return await db.SearchedEntities.Where(s => s.LastSearchedAt < cutoff).ExecuteDeleteAsync(ct);
    }
}
