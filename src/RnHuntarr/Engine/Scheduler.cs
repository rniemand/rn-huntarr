using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>
/// §13 scheduler: every 60 s, fires each enabled entry whose [time, time + 4 min) window contains the local time,
/// at most once per day (SCHED-04). Actions change <c>paused</c> and <c>cap_override</c>, never <c>enabled</c> (SCHED-05), or save a backup (OPS-09), which is caught up when missed (SCHED-12).
/// </summary>
public sealed partial class Scheduler(IServiceScopeFactory scopes, SettingsChanged changed, TimeProvider clock, BackgroundJobs jobs, ILogger<Scheduler> log)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(4);
    public const int KeepRuns = 50;
    public static readonly string[] WeekDays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await jobs.Run(BackgroundJobs.Schedules, () => Tick(ct), ct);
                if (_away is { } since) // NOTIFY-27: this asks the database every minute anyway
                {
                    _away = null;
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<Notify.NotifyRules>().DatabaseBack(clock.GetUtcNow() - since);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (DatabaseOutage.Is(e)) _away ??= clock.GetUtcNow();
                log.LogError(e, "Schedule check failed");
            }
            try { await Task.Delay(Interval, clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>NOTIFY-27: since when the database can't be reached.</summary>
    private DateTimeOffset? _away;

    /// <summary>SCHED-12: the local time of the last check that worked; null until the first one since RnHuntarr started.</summary>
    private DateTime? _checked;

    /// <summary>One check. Public for tests.</summary>
    public async Task Tick(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).DateTime;
        var today = DateOnly.FromDateTime(local);
        var gap = _checked is not { } last || local - last >= Window; // RnHuntarr was off, the computer asleep, or the clock put forward

        // HOME-25; before the schedules, so that one that pauses now has its way
        var utc = clock.GetUtcNow().UtcDateTime;
        if (await db.Instances.Where(i => i.PausedUntil <= utc).ExecuteUpdateAsync(s => s.SetProperty(i => i.Paused, false).SetProperty(i => i.PausedUntil, (DateTime?)null), ct) > 0)
        {
            log.LogInformation("Hunting goes on: the pause is over");
            changed.Publish();
        }

        foreach (var schedule in await db.Schedules.Where(s => s.Enabled).OrderBy(s => s.Hour).ThenBy(s => s.Minute).ToListAsync(ct))
        {
            // Yesterday too: a 23:58 entry's window runs into today.
            foreach (var day in new[] { today, today.AddDays(-1) })
            {
                var start = day.ToDateTime(new TimeOnly(schedule.Hour, schedule.Minute));
                if (local < start || local >= start + Window || schedule.LastFiredOn >= day) continue;
                if (schedule.Days.Count > 0 && !schedule.Days.Contains(WeekDayName(day))) continue;
                schedule.LastFiredOn = day;
                await Fire(db, schedule, scope.ServiceProvider, ct);
                break;
            }

            // SCHED-12: only backups; hunting paused or resumed hours late could be the wrong thing by now.
            if (gap && schedule.Action == "backup" && LastDue(schedule, local) is { } due && !(schedule.LastFiredOn >= DateOnly.FromDateTime(due))
                && due > TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(schedule.CreatedAt, DateTimeKind.Utc), clock.LocalTimeZone))
            {
                schedule.LastFiredOn = DateOnly.FromDateTime(due);
                await Fire(db, schedule, scope.ServiceProvider, ct, due);
            }
        }
        _checked = local;
    }

    /// <summary>SCHED-17: runs an entry now, on or off; its next run stays as it was. Null when there is no such entry.</summary>
    public async Task<ScheduleRun?> RunNow(Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        return await db.Schedules.FindAsync([id], ct) is { } schedule ? await Fire(db, schedule, scope.ServiceProvider, ct) : null;
    }

    /// <summary>The last time at or before <paramref name="local"/> that the entry was due.</summary>
    private static DateTime? LastDue(Schedule schedule, DateTime local) => Enumerable.Range(0, 8)
        .Select(back => DateOnly.FromDateTime(local).AddDays(-back))
        .Where(day => schedule.Days.Count == 0 || schedule.Days.Contains(WeekDayName(day)))
        .Select(day => (DateTime?)day.ToDateTime(new TimeOnly(schedule.Hour, schedule.Minute)))
        .FirstOrDefault(start => start <= local);

    public static string WeekDayName(DateOnly day) => WeekDays[((int)day.DayOfWeek + 6) % 7];

    private async Task<ScheduleRun> Fire(HuntarrDb db, Schedule schedule, IServiceProvider services, CancellationToken ct, DateTime? missed = null)
    {
        var backup = schedule.Action == "backup";
        var kept = backup ? await db.GeneralSettings.Select(g => new { g.BackupKeep, g.BackupFolder }).SingleAsync(ct) : null;
        var (status, message) = kept is not null
            ? Backup.Save(services.GetRequiredService<DatabaseConfig>(), services.GetRequiredService<AppPaths>(), clock, kept.BackupKeep, kept.BackupFolder)
            : ParseSpeedLimit(schedule.Action) is { } kb ? await Sabnzbd.SabnzbdLimits.Schedule(db, services.GetRequiredService<IHttpClientFactory>(), clock, kb, ct)
            : schedule.Action is EncodePause or EncodeResume ? await Encoding(db, services.GetRequiredService<Transcode.Encoder>(), schedule.Action == EncodePause, ct)
            : Apply(db, schedule.Action, schedule.Target);
        if (missed is { } due) message += $" It was due at {due:yyyy-MM-dd HH:mm}, when RnHuntarr wasn't running.";
        if (status == "error") // before the save below: a full disk fails that too
        {
            var notify = services.GetService<Notify.NotifyRules>();
            if (backup) notify?.BackupFailed(message);
            else notify?.ScheduleFailed(message);
        }
        var run = new ScheduleRun
        {
            Timestamp = clock.GetUtcNow().UtcDateTime, ScheduleId = schedule.Id, Action = schedule.Action, Target = schedule.Target,
            Status = status, Message = message,
        };
        db.ScheduleRuns.Add(run);
        await db.SaveChangesAsync(ct);
        var old = await db.ScheduleRuns.OrderByDescending(r => r.Id).Skip(KeepRuns).Select(r => r.Id).ToListAsync(ct);
        if (old.Count > 0) await db.ScheduleRuns.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(ct);

        if (status == "error")
        {
            log.LogWarning("Schedule {Action} on {Target}: {Message}", schedule.Action, schedule.Target, message);
            jobs.Problem(BackgroundJobs.Schedules, message);
        }
        else log.LogInformation("Schedule {Action} on {Target}: {Message}", schedule.Action, schedule.Target, message);
        if (status == "success" && !ForEverything(schedule.Action)) changed.Publish(); // loops reload: a resumed one wakes, a paused one stops after its cycle
        return run;
    }

    public const string EncodePause = "encode-pause", EncodeResume = "encode-resume"; // SCHED-19

    /// <summary>OPS-09, SCHED-18, 19: not about hunting, so without a target.</summary>
    public static bool ForEverything(string action) => action is "backup" or EncodePause or EncodeResume || ParseSpeedLimit(action) is not null;

    private static async Task<(string Status, string Message)> Encoding(HuntarrDb db, Transcode.Encoder encoder, bool pause, CancellationToken ct)
    {
        await encoder.SetPaused(db, pause, ct);
        return ("success", pause ? "Paused encoding. What runs now finishes." : "Resumed encoding.");
    }

    /// <summary>Changes the targeted instances (tracked, saved by the caller). Returns the run status and message.</summary>
    private static (string Status, string Message) Apply(HuntarrDb db, string action, string target)
    {
        var instances = db.Instances.Where(i => i.DeletedAt == null).AsEnumerable().Where(i => ArrApps.Supported.Contains(i.App));
        if (target == "global") { }
        else if (target.StartsWith("app:") && SettingsEndpoints.ParseApp(target[4..]) is { } app) instances = instances.Where(i => i.App == app);
        else if (target.StartsWith("instance:") && Guid.TryParse(target[9..], out var id)) instances = instances.Where(i => i.Id == id);
        else return ("error", $"Unknown target '{target}'.");
        var list = instances.ToList();
        if (list.Count == 0)
            return target.StartsWith("instance:") ? ("error", "The instance no longer exists.") : ("skipped", "No instances to change.");

        var count = list.Count == 1 ? $"{list[0].Name}" : $"{list.Count} instances";
        switch (action)
        {
            case "pause":
                list.ForEach(i => (i.Paused, i.PausedUntil) = (true, null));
                return ("success", $"Paused {count}.");
            case "resume":
                list.ForEach(i => (i.Paused, i.PausedUntil) = (false, null));
                return ("success", $"Resumed {count}.");
            case "restore-cap":
                list.ForEach(i => i.CapOverride = null);
                return ("success", $"Hourly cap back to the configured value on {count}.");
            default:
                if (ParseApiLimit(action) is not { } n) return ("error", $"Unknown action '{action}'.");
                list.ForEach(i => i.CapOverride = n);
                return ("success", $"Hourly cap set to {n} on {count}.");
        }
    }

    /// <summary><c>api-N</c> with N in 1..500 (the hourly cap range); null otherwise.</summary>
    public static int? ParseApiLimit(string action) =>
        ApiLimit().Match(action) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) && n is >= 1 and <= 500 ? n : null;

    /// <summary>SCHED-18: <c>sab-limit-N</c>, SABnzbd's speed limit in KB/s, 0 for none; null otherwise.</summary>
    public static int? ParseSpeedLimit(string action) =>
        SpeedLimit().Match(action) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var kb) && SabnzbdInstance.IsLimit(kb) ? kb : null;

    [GeneratedRegex(@"^sab-limit-(0|[1-9]\d{2,7})\z")]
    private static partial Regex SpeedLimit();

    [GeneratedRegex(@"^api-([1-9]\d{0,2})$")]
    private static partial Regex ApiLimit();
}
