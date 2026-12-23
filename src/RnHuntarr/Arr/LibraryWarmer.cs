using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>
/// CACHE-15: keeps the slow library lists in the cache, so the library's tabs don't wait for them: a minute after the start and then hourly,
/// the shows, movies, artists and albums and, while encoding is on, the track files of the artists that changed (CACHE-14), two at a time to go easy on Lidarr.
/// </summary>
public sealed class LibraryWarmer(IServiceScopeFactory scopes, ArrClientFactory arr, ArrCache cache, TimeProvider clock, IConfiguration config,
    BackgroundJobs jobs, ILogger<LibraryWarmer> log) : BackgroundService
{
    private static readonly TimeSpan After = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private readonly HashSet<Guid> _failing = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As SONGS_BACKGROUND: the test host turns this off.
        if (!config.GetValue("LIBRARY_BACKGROUND", true)) return;
        try
        {
            for (var wait = After; ; wait = Interval)
            {
                await Task.Delay(wait, clock, ct);
                try { await jobs.Run(BackgroundJobs.Library, () => Check(ct), ct); }
                catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Loading the library lists failed"); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public async Task Check(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var instances = await db.Instances.AsNoTracking().Where(i => (i.App == ArrApp.Sonarr || i.App == ArrApp.Radarr || i.App == ArrApp.Lidarr) && i.DeletedAt == null && i.Enabled).ToListAsync(ct);
        foreach (var instance in instances.Where(i => i.ApiUrl != "" && i.HasApiKey))
            try
            {
                var client = arr.Create(instance, settings);
                switch (instance.App)
                {
                    case ArrApp.Sonarr: await LibraryEndpoints.AllSeries(cache, instance, client, false, ct); break;
                    case ArrApp.Radarr: await LibraryEndpoints.AllMovies(cache, instance, client, false, ct); break;
                    default:
                        await LibraryEndpoints.AllAlbums(cache, instance, client, false, ct);
                        if (settings.EncodingEnabled) await LibraryEndpoints.AllFiles(cache, instance, client, true, true, use: null, ct, parallel: 2);
                        else await LibraryEndpoints.Artists(cache, instance, client, false, ct);
                        break;
                }
                _failing.Remove(instance.Id);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                jobs.Problem(BackgroundJobs.Library, $"{instance.Name}: {ArrErrors.Describe(e, instance.App)}");
                if (_failing.Add(instance.Id)) // once per outage
                    log.LogWarning("Couldn't load {Instance}'s library lists ahead, trying again hourly: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
            }
    }
}
