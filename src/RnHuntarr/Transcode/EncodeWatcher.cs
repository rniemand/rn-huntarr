using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

public sealed record LidarrHistoryEvent(int AlbumId, int ArtistId);
/// <summary>VENC-12: a Sonarr or Radarr import (only the field of its own app is set).</summary>
public sealed record VideoHistoryEvent(int EpisodeId = 0, int MovieId = 0);

/// <summary>
/// ENC-06: while auto-encode is on, asks each Lidarr instance every minute for the tracks it imported since the last
/// look, and queues their albums' files. It starts from the moment it's turned on (or RnHuntarr starts): the existing
/// library is never queued by itself. VENC-12: the same for Sonarr episodes and Radarr movies, each app with its own switch.
/// </summary>
public sealed class EncodeWatcher(IServiceScopeFactory scopes, ArrClientFactory arr, Encoder encoder, HandBrake handBrake, EncodePaths paths,
    TimeProvider clock, ILogger<EncodeWatcher> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly Dictionary<Guid, DateTimeOffset> _since = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Check(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Checking for new imports to encode failed");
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
        List<ArrApp> apps = [.. new[] { (ArrApp.Lidarr, settings.EncodingEnabled && settings.EncodingAuto),
            (ArrApp.Sonarr, settings.VideoEncodingSonarr && settings.VideoAutoSonarr), (ArrApp.Radarr, settings.VideoEncodingRadarr && settings.VideoAutoRadarr) }
            .Where(a => a.Item2).Select(a => a.Item1)];
        var instances = await db.Instances.AsNoTracking()
            .Where(i => apps.Contains(i.App) && i.DeletedAt == null && i.ApiUrl != "" && i.ApiKey != "").ToListAsync(ct);
        foreach (var gone in _since.Keys.Except(instances.Select(i => i.Id)).ToList()) _since.Remove(gone); // turned off: start afresh when back on
        foreach (var instance in instances)
        {
            var now = clock.GetUtcNow();
            if (!_since.TryGetValue(instance.Id, out var since))
            {
                _since[instance.Id] = now;
                continue;
            }
            try
            {
                var client = arr.Create(instance, settings);
                if (instance.App != ArrApp.Lidarr)
                {
                    await CheckVideo(db, client, instance, settings, since, ct);
                    _since[instance.Id] = now;
                    continue;
                }
                var events = await client.Get<List<LidarrHistoryEvent>>(
                    $"history/since?date={Uri.EscapeDataString(since.UtcDateTime.ToString("o"))}&eventType=trackFileImported", ct);
                foreach (var album in events.Select(e => e.AlbumId).Where(a => a > 0).Distinct())
                {
                    var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={album}", ct);
                    var queued = await encoder.Enqueue(db, instance.Id, files, settings, ct);
                    if (queued > 0) log.LogInformation("Queued {Count} new tracks from {Instance} to encode", queued, instance.Name);
                }
                _since[instance.Id] = now;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("Couldn't check {Instance} for new imports to encode: {Error}", instance.Name, ArrErrors.Describe(e, instance.App));
            }
        }
    }

    /// <summary>VENC-12: queues the episode or movie files a Sonarr or Radarr instance imported since <paramref name="since"/>.</summary>
    private async Task CheckVideo(HuntarrDb db, ArrClient client, Instance instance, GeneralSettings settings, DateTimeOffset since, CancellationToken ct)
    {
        var events = await client.Get<List<VideoHistoryEvent>>(
            $"history/since?date={Uri.EscapeDataString(since.UtcDateTime.ToString("o"))}&eventType=downloadFolderImported", ct);
        if (events.Count == 0) return;
        var (preset, error) = await VideoEndpoints.Preset(settings, instance.App, handBrake, paths, ct);
        if (preset is null)
        {
            log.LogWarning("{Instance} imported new files, but they can't be encoded now: {Reason}", instance.Name, error);
            return;
        }
        var files = new List<VideoFile>();
        if (instance.App == ArrApp.Sonarr)
            foreach (var episodeId in events.Select(e => e.EpisodeId).Where(e => e > 0).Distinct())
            {
                var episode = await client.Get<SonarrEpisode>($"episode/{episodeId}", ct);
                if (!episode.HasFile || episode.EpisodeFileId <= 0) continue; // replaced or deleted since
                var f = await client.Get<SonarrEpisodeFile>($"episodefile/{episode.EpisodeFileId}", ct);
                files.Add(new VideoFile(f.Id, f.SeriesId, f.SeasonNumber, settings.LocalPath(ArrApp.Sonarr, f.Path)));
            }
        else
            foreach (var movieId in events.Select(e => e.MovieId).Where(m => m > 0).Distinct())
                if ((await client.Get<RadarrMovieIn>($"movie/{movieId}", ct)).MovieFile is { Id: > 0 } m)
                    files.Add(new VideoFile(m.Id, movieId, 0, settings.LocalPath(ArrApp.Radarr, m.Path)));
        var queued = await encoder.EnqueueVideo(db, instance.Id, instance.App, files.DistinctBy(f => f.Id), preset, HandBrake.Options(settings), ct);
        if (queued > 0) log.LogInformation("Queued {Count} new files from {Instance} to encode", queued, instance.Name);
    }
}
