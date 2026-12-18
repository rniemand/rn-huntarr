using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Transcode;

/// <summary>
/// ENC-06: while auto-encode is on, queues the albums each Lidarr instance imported tracks for. It starts from the moment
/// it's turned on (or RnHuntarr starts): the existing library is never queued by itself. VENC-12: the same for Sonarr
/// episodes and Radarr movies, each app with its own switch. The history comes from <see cref="HistoryWatcher"/> (CACHE-05).
/// </summary>
public sealed class EncodeWatcher(Encoder encoder, HandBrake handBrake, EncodePaths paths, ILogger<EncodeWatcher> log)
{
    private readonly Dictionary<Guid, DateTimeOffset> _since = [];

    /// <summary>Forgets instances no longer watched, so they start afresh when back.</summary>
    public void Keep(IEnumerable<Guid> instances)
    {
        foreach (var gone in _since.Keys.Except(instances).ToList()) _since.Remove(gone);
    }

    /// <summary>Queues what <paramref name="events"/> (the history since <paramref name="from"/>, read at <paramref name="now"/>)
    /// imported, if auto-encode is on for the instance's app. Throws when the *arr couldn't be asked, so the look is repeated.</summary>
    public async Task Handle(HuntarrDb db, ArrClient client, Instance instance, GeneralSettings settings, List<HistoryEvent> events,
        DateTimeOffset from, DateTimeOffset now, CancellationToken ct)
    {
        var on = instance.App switch
        {
            ArrApp.Lidarr => settings.EncodingEnabled && settings.EncodingAuto,
            ArrApp.Sonarr => settings.VideoEncodingSonarr && settings.VideoAutoSonarr,
            ArrApp.Radarr => settings.VideoEncodingRadarr && settings.VideoAutoRadarr,
            _ => false,
        };
        if (!on)
        {
            _since.Remove(instance.Id); // turned off: start afresh when back on
            return;
        }
        if (!_since.TryGetValue(instance.Id, out var since))
        {
            _since[instance.Id] = now; // the first look only notes the time
            return;
        }
        // The history may reach further back than auto-encode has been on (the cache catching up after a restart).
        if (from < since) events = [.. events.Where(e => e.Date >= since)];
        if (instance.App != ArrApp.Lidarr) await CheckVideo(db, client, instance, settings, events.Where(e => e.EventType == "downloadFolderImported").ToList(), ct);
        else
            foreach (var album in events.Where(e => e.EventType == "trackFileImported").Select(e => e.AlbumId).Where(a => a > 0).Distinct())
            {
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={album}", ct);
                var queued = await encoder.Enqueue(db, instance.Id, files, settings, ct, newOnly: true);
                if (queued > 0) log.LogInformation("Queued {Count} new tracks from {Instance} to encode", queued, instance.Name);
            }
        _since[instance.Id] = now;
    }

    /// <summary>VENC-12: queues the episode or movie files a Sonarr or Radarr instance imported.</summary>
    private async Task CheckVideo(HuntarrDb db, ArrClient client, Instance instance, GeneralSettings settings, List<HistoryEvent> events, CancellationToken ct)
    {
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
