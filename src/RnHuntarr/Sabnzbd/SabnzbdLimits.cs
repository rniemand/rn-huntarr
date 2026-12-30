using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Watch;

namespace RnHuntarr.Sabnzbd;

/// <summary>
/// SAB-27: slows SABnzbd down to <see cref="SabnzbdInstance.WatchingLimitKb"/> while anyone watches a video, and puts back the limit it had.
/// Also sets the limits of schedules (SCHED-18), which mustn't undo that.
/// </summary>
public sealed class SabnzbdLimits(IServiceScopeFactory scopes, IHttpClientFactory http, WatchSessions sessions, IConfiguration config, TimeProvider clock,
    ILogger<SabnzbdLimits> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    /// <summary>How long after the last video the limit stays: a pause or the next episode isn't the end.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromMinutes(2);

    private DateTimeOffset _watched = clock.GetUtcNow(); // also at a start: players say within seconds that they still play
    private bool _slowed = true; // maybe: left so by the last run; false saves asking the database while nobody watches
    private readonly HashSet<Guid> _failing = []; // logged once per outage

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("SABNZBD_SPEED_BACKGROUND", true)) return; // as SabnzbdSpeedHistory: not in the tests
        using var timer = new PeriodicTimer(Interval, clock);
        var down = false;
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await Tick(ct);
                down = false;
            }
            catch (Exception e) when (DatabaseOutage.Is(e) && down) { } // DB-14: logged once
            catch (Exception e) when (e is not OperationCanceledException)
            {
                down = DatabaseOutage.Is(e);
                log.LogError(e, "Setting SABnzbd's speed limit while someone watches failed");
            }
        }
    }

    /// <summary>One look. Public for tests.</summary>
    public async Task Tick(CancellationToken ct = default)
    {
        var watching = sessions.Watched(TimeSpan.Zero);
        if (watching) _watched = clock.GetUtcNow();
        else if (!_slowed || clock.GetUtcNow() - _watched < Linger) return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var left = false;
        foreach (var i in await db.SabnzbdInstances.Where(i => i.ApiUrl != "" && i.ApiKey != "" && (i.SlowedToKb != null || i.Enabled && i.WatchingLimitKb > 0)).ToListAsync(ct))
        {
            try
            {
                await Look(db, i, SabnzbdClient.Create(http, i, general, clock), watching && i.Enabled ? i.WatchingLimitKb : 0, ct);
                _failing.Remove(i.Id);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && !DatabaseOutage.Is(e))
            {
                if (_failing.Add(i.Id)) log.LogWarning("Couldn't change the speed limit of SABnzbd {Name}; trying again: {Error}", i.Name, SabnzbdClient.Describe(e));
            }
            left |= i.SlowedToKb is not null;
        }
        _slowed = left;
    }

    /// <param name="wanted">The limit for now; 0: nobody watches, or it is off.</param>
    private async Task Look(HuntarrDb db, SabnzbdInstance i, SabnzbdClient client, int wanted, CancellationToken ct)
    {
        if ((i.SlowedToKb ?? 0) == wanted) return;
        var now = await Limit(client, ct);
        if (i.SlowedToKb is { } to)
        {
            if (now == to) await client.SetSpeedLimit(now = i.SlowedFromKb, ct); // else someone chose another meanwhile, which stays
            (i.SlowedToKb, i.SlowedFromKb) = (null, 0);
            await db.SaveChangesAsync(ct);
            log.LogInformation("SABnzbd {Name}: the speed limit is back to {Limit}", i.Name, Text(now));
        }
        if (wanted == 0 || now > 0 && now <= wanted) return;
        (i.SlowedToKb, i.SlowedFromKb) = (wanted, now);
        await db.SaveChangesAsync(ct); // first, so a crash in between can't leave SABnzbd slow for good
        try { await client.SetSpeedLimit(wanted, ct); }
        catch
        {
            (i.SlowedToKb, i.SlowedFromKb) = (null, 0);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        log.LogInformation("SABnzbd {Name}: limited to {Limit} while someone watches", i.Name, Text(wanted));
    }

    /// <summary>SCHED-18: every enabled SABnzbd. Returns a schedule run's status and message; the caller saves.</summary>
    public static async Task<(string Status, string Message)> Schedule(HuntarrDb db, IHttpClientFactory http, TimeProvider clock, int kb, CancellationToken ct)
    {
        var all = await db.SabnzbdInstances.Where(i => i.Enabled && i.ApiUrl != "" && i.ApiKey != "").OrderBy(i => i.Name).ToListAsync(ct);
        if (all.Count == 0) return ("skipped", "There is no SABnzbd to limit.");
        var general = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var (said, failed) = (new List<string>(), false);
        foreach (var i in all)
        {
            try
            {
                var client = SabnzbdClient.Create(http, i, general, clock);
                if (i.SlowedToKb is { } to && (kb == 0 || kb > to) && await Limit(client, ct) == to)
                {
                    i.SlowedFromKb = kb;
                    said.Add($"{i.Name}: {Text(kb)} once nobody watches any more.");
                    continue;
                }
                await client.SetSpeedLimit(kb, ct);
                said.Add($"{i.Name}: {Text(kb)}.");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failed = true;
                said.Add($"{i.Name}: {SabnzbdClient.Describe(e)}");
            }
        }
        return (failed ? "error" : "success", string.Join(" ", said));
    }

    private static async Task<int> Limit(SabnzbdClient client, CancellationToken ct) => (int)Math.Round((await client.GetQueue(1, 1, ct)).LimitKb);

    private static string Text(int kb) => kb == 0 ? "no limit" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kb / 1024.0:0.#} MB/s");
}
