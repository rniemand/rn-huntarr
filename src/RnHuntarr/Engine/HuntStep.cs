using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine;

/// <summary>
/// The hunt part of a cycle (§6.1 steps 5–7): cap gate (HUNT-05), queue gate (HUNT-06), then the app's missing
/// (HUNT-07) and upgrade (HUNT-08) strategies. An error in one step is logged and doesn't stop the next.
/// </summary>
public sealed class HuntStep(
    IServiceScopeFactory scopes, IEnumerable<IHuntStrategy> strategies, TimeProvider clock, Random random, ILogger<HuntStep> log)
    : IHuntStep
{
    public async Task<string?> RunAsync(Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var hunted = await Hunt(new HuntContext(db, instance, general, client, clock, random, log), instance, general, client, ct);

        // HUNT-09: after the hunt, even when a gate skipped it (DEF-15). A paused instance never gets here (HUNT-03).
        var swaparr = await db.SwaparrSettings.AsNoTracking().SingleAsync(ct);
        if (!swaparr.Enabled || !instance.SwaparrEnabled) return hunted;
        string? swapped;
        using (log.BeginAppScope("swaparr", instance.Name))
        {
            try
            {
                swapped = await new Swaparr(db, clock, log).RunAsync(instance, swaparr, client, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                swapped = $"Swaparr failed: {ArrErrors.Describe(e, instance.App)}";
                log.LogError(e, "{Result}", swapped);
            }
        }
        return swapped is null ? hunted : $"{hunted ?? "OK"}; {swapped}";
    }

    private async Task<string?> Hunt(HuntContext hunt, Instance instance, GeneralSettings general, ArrClient client, CancellationToken ct)
    {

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
