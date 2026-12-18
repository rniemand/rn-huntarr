using RnHuntarr.Data;
using RnHuntarr.Sabnzbd;

namespace RnHuntarr.Engine;

/// <summary>
/// LIMIT-01..03: the global daily download limit. Before each hunt, today's downloads of every enabled SABnzbd
/// (<c>server_stats</c> "day") are added up; once they reach the limit, hunting stops and no hunt asks SABnzbd again
/// until the next local day. If SABnzbd can't be read, hunting carries on (as for the queue gate, HUNT-06).
/// </summary>
public sealed class DailyDownloadLimit(IServiceScopeFactory scopes, IHttpClientFactory http, TimeProvider clock, ILogger<DailyDownloadLimit> log,
    Notify.NotifyRules? notify = null)
{
    public const long BytesPerGb = 1024L * 1024 * 1024; // SABnzbd's sizes are 1024-based

    /// <param name="Downloaded">Bytes downloaded today, all enabled SABnzbd instances together; null when unknown.</param>
    /// <param name="ResumesAt">Start of the next local day, when the limit is reached.</param>
    public sealed record Status(int LimitGb, long? Downloaded, bool Reached, DateTimeOffset? ResumesAt, string? Error);

    private readonly Lock _gate = new();
    private DateOnly? _reachedOn;
    private long _reachedAt;

    /// <summary>A reason to skip this cycle, or null to hunt.</summary>
    public async Task<string?> Check(GeneralSettings general, CancellationToken ct)
    {
        var s = await Read(general, ct);
        return s.Reached ? $"Daily download limit reached ({Gb(s.Downloaded ?? 0)} of {s.LimitGb} GB); hunting resumes at midnight" : null;
    }

    /// <param name="live">Ask SABnzbd even once the limit is reached, to show what it has downloaded since (its queue carries on).</param>
    public async Task<Status> Read(GeneralSettings general, CancellationToken ct, bool live = false)
    {
        var limit = general.DailyDownloadLimitGb;
        if (limit <= 0) return new(0, null, false, null, null);
        var today = Today();
        Status? reached = null;
        lock (_gate)
        {
            // Reached today at the same or a lower limit: it stays reached until tomorrow, whatever SABnzbd says.
            if (_reachedOn == today && _reachedAt >= limit * BytesPerGb) reached = new(limit, _reachedAt, true, Tomorrow(), null);
        }
        if (reached is not null && !live) return reached;

        long total = 0;
        string? error = null;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var instances = db.SabnzbdInstances.Where(i => i.Enabled).ToList().Where(i => i.ApiUrl.Length > 0 && i.HasApiKey).ToList();
            if (instances.Count == 0) return reached ?? new(limit, null, false, null, "No enabled SABnzbd instance to read.");
            foreach (var i in instances)
            {
                try
                {
                    total += (await SabnzbdClient.Create(http, i, general, clock).GetStats(ct)).Day;
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    error = $"{i.Name}: {SabnzbdClient.Describe(e)}";
                    if (reached is null) log.LogWarning("Could not read today's downloads from SABnzbd {Name} ({Error}); hunting anyway", i.Name, SabnzbdClient.Describe(e));
                }
            }
        }
        if (reached is not null && (error is not null || total < reached.Downloaded)) return reached;
        if (error is not null) return new(limit, null, false, null, error);
        if (total < limit * BytesPerGb) return new(limit, total, false, null, null);

        lock (_gate)
        {
            if (_reachedOn != today)
            {
                log.LogInformation("Daily download limit reached: {Downloaded} of {Limit} GB; hunting stops until midnight", Gb(total), limit);
                notify?.DownloadLimitReached($"{Gb(total)} of {limit} GB downloaded today; hunting stops until midnight"); // NOTIFY-04
            }
            (_reachedOn, _reachedAt) = (today, total);
        }
        return new(limit, total, true, Tomorrow(), null);
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).DateTime);

    private DateTimeOffset Tomorrow()
    {
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone);
        var midnight = local.Date.AddDays(1);
        return new DateTimeOffset(midnight, clock.LocalTimeZone.GetUtcOffset(midnight));
    }

    private static string Gb(long bytes) => (bytes / (double)BytesPerGb).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
}
