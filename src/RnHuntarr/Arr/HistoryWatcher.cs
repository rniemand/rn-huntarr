using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using RnHuntarr.Notify;
using RnHuntarr.Transcode;

namespace RnHuntarr.Arr;

/// <summary>One *arr history record: only the ids of its own app are set.</summary>
public sealed record HistoryEvent(string? EventType = null, DateTimeOffset Date = default, int SeriesId = 0, int EpisodeId = 0, int MovieId = 0,
    int AlbumId = 0, int ArtistId = 0, HistoryEpisode? Episode = null, string? SourceTitle = null);
/// <summary>HIST-10: Sonarr's <c>includeEpisode</c>, for the season.</summary>
public sealed record HistoryEpisode(int SeasonNumber);

/// <summary>
/// CACHE-05 (§7): every minute, asks each Sonarr, Radarr and Lidarr instance for its history since the last look and
/// invalidates the cache entries of whatever was imported, deleted or renamed outside RnHuntarr. The same events feed
/// auto-encode (ENC-06, VENC-12), the "ready to watch" notifications (NOTIFY-12) and the results of searches (HIST-10), so the *arr is asked once.
/// </summary>
public sealed class HistoryWatcher(IServiceScopeFactory scopes, ArrClientFactory arr, ArrCache cache, EncodeWatcher encode, MediaNotices notices, NotifyRules notify, TimeProvider clock,
    BackgroundJobs jobs, ILogger<HistoryWatcher> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    /// <summary>The longest gap caught up from history; after a longer one the instance's entries are all invalidated.</summary>
    public static readonly TimeSpan CatchUp = TimeSpan.FromHours(24);

    private static readonly Dictionary<ArrApp, HashSet<string>> FileEvents = new()
    {
        [ArrApp.Sonarr] = ["downloadFolderImported", "seriesFolderImported", "episodeFileDeleted", "episodeFileRenamed"],
        [ArrApp.Radarr] = ["downloadFolderImported", "movieFolderImported", "movieFileDeleted", "movieFileRenamed"],
        [ArrApp.Lidarr] = ["trackFileImported", "trackFileDeleted", "trackFileRenamed", "trackFileRetagged", "albumImportIncomplete", "downloadImported"],
    };

    private readonly Dictionary<Guid, DateTimeOffset> _since = [];
    private readonly HashSet<Guid> _failing = [];
    private readonly HashSet<Guid> _resultsCaughtUp = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await jobs.Run(BackgroundJobs.History, () => Check(ct), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; } // stopped mid-check
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Checking the *arr history failed");
            }
            try { await Task.Delay(Interval, clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task Check(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var instances = await db.Instances.AsNoTracking()
            .Where(i => FileEvents.Keys.Contains(i.App) && i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "").ToListAsync(ct);
        foreach (var gone in _since.Keys.Except(instances.Select(i => i.Id)).ToList()) _since.Remove(gone);
        encode.Keep(instances.Select(i => i.Id));
        foreach (var instance in instances)
        {
            var now = clock.GetUtcNow();
            var client = arr.Create(instance, settings);
            if (!_since.TryGetValue(instance.Id, out var since))
            {
                // First look since RnHuntarr started: catch up from the oldest entry, so changes made while it was down count.
                var fetched = await db.ArrCache.Where(e => e.InstanceId == instance.Id && !e.Invalid).MinAsync(e => (DateTime?)e.FetchedAt, ct);
                DateTimeOffset? oldest = fetched is { } f ? new DateTimeOffset(DateTime.SpecifyKind(f, DateTimeKind.Utc)) : null;
                if (oldest is null || now - oldest > CatchUp)
                {
                    if (oldest is not null) await cache.InvalidatePrefix(instance.Id, ""); // too long ago to catch up: all of it
                    _since[instance.Id] = now;
                    notices.Handle(instance, [], now);
                    await encode.Handle(db, client, instance, settings, [], now, now, ct); // auto-encode starts from now
                    continue;
                }
                since = oldest.Value;
            }
            try
            {
                // HIST-10: what was grabbed or imported while RnHuntarr was down, once per start
                if (!_resultsCaughtUp.Contains(instance.Id))
                {
                    if (await SearchResults.AnyOpen(db, instance.Id, ct))
                        notify.ItemsKeepFailing(instance, await SearchResults.Record(db, instance, await Since(client, instance, now - CatchUp, ct), ct));
                    _resultsCaughtUp.Add(instance.Id);
                }
                var events = await Since(client, instance, since, ct);
                notify.ItemsKeepFailing(instance, await SearchResults.Record(db, instance, events, ct)); // NOTIFY-15
                notices.Handle(instance, events, now);
                await Invalidate(instance, client, events);
                await encode.Handle(db, client, instance, settings, events, since, now, ct);
                _since[instance.Id] = now; // only once both worked: a failed look is repeated from the same point
                if (_failing.Remove(instance.Id)) log.LogInformation("Reading {Instance}'s history works again", instance.Name);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                jobs.Problem(BackgroundJobs.History, $"{instance.Name}: {ArrErrors.Describe(e, instance.App)}");
                if (_failing.Add(instance.Id)) // once per outage, not every minute
                    log.LogWarning("Couldn't read {Instance}'s history: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
            }
        }
    }

    internal static Task<List<HistoryEvent>> Since(ArrClient client, Instance instance, DateTimeOffset since, CancellationToken ct) =>
        client.Get<List<HistoryEvent>>($"history/since?date={Uri.EscapeDataString(since.UtcDateTime.ToString("o"))}"
            + (instance.App == ArrApp.Sonarr ? "&includeEpisode=true" : ""), ct);

    /// <summary>§6, outside RnHuntarr: what each file event touched. Grabs and failed downloads change no library data.</summary>
    private async Task Invalidate(Instance instance, ArrClient client, List<HistoryEvent> events)
    {
        var files = events.Where(e => e.EventType is { } t && FileEvents[instance.App].Contains(t)).ToList();
        switch (instance.App)
        {
            case ArrApp.Sonarr:
                foreach (var series in files.Select(e => e.SeriesId).Distinct())
                    await LibraryEndpoints.SeriesChanged(cache, instance.Id, series, episodes: true);
                break;
            case ArrApp.Radarr:
                foreach (var movie in files.Select(e => e.MovieId).Distinct())
                    if (movie > 0) await LibraryEndpoints.MovieChanged(cache, instance.Id, movie);
                    else await cache.InvalidatePrefix(instance.Id, "movie");
                break;
            case ArrApp.Lidarr:
                foreach (var e in files.DistinctBy(e => (e.ArtistId, e.AlbumId)))
                    await LibraryEndpoints.ArtistChanged(cache, instance.Id, e.ArtistId, e.AlbumId > 0 ? e.AlbumId : null, files: true);
                break;
        }
    }
}
