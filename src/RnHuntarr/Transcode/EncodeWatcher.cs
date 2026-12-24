using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Subtitles;

namespace RnHuntarr.Transcode;

/// <summary>
/// ENC-06: while auto-encode is on, queues the albums each Lidarr instance imported tracks for. It starts from the moment
/// it's turned on (or RnHuntarr starts): the existing library is never queued by itself. VENC-12: the same for Sonarr
/// episodes and Radarr movies, each app with its own switch. SUBS-21: likewise the audio and subtitles in other languages of those files. The history comes from <see cref="HistoryWatcher"/> (CACHE-05).
/// </summary>
public sealed class EncodeWatcher(Encoder encoder, HandBrake handBrake, EncodePaths paths, Media.MediaScanner scanner, ILogger<EncodeWatcher> log)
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
        var removes = instance.App != ArrApp.Lidarr && (settings.RemovalAutoAudio || settings.RemovalAutoSubtitles);
        var encodes = instance.App switch
        {
            ArrApp.Lidarr => settings.EncodingEnabled && settings.EncodingAuto,
            ArrApp.Sonarr => settings.VideoEncodingSonarr && settings.VideoAutoSonarr,
            ArrApp.Radarr => settings.VideoEncodingRadarr && settings.VideoAutoRadarr,
            _ => false,
        };
        if (!encodes && !removes)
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
        if (instance.App != ArrApp.Lidarr)
        {
            var files = await Imported(client, instance, settings, events.Where(e => e.EventType == "downloadFolderImported").ToList(), ct);
            if (removes && files.Count > 0) await Clean(db, instance, settings, files, ct); // first: what is encoded is then without them
            if (encodes && files.Count > 0) await CheckVideo(db, instance, settings, files.ConvertAll(f => f.File), ct);
        }
        else
            foreach (var album in events.Where(e => e.EventType == "trackFileImported").Select(e => e.AlbumId).Where(a => a > 0).Distinct())
            {
                var files = await client.Get<List<LidarrTrackFile>>($"trackfile?albumId={album}", ct);
                var queued = await encoder.Enqueue(db, instance.Id, files, settings, ct, newOnly: true);
                if (queued > 0) log.LogInformation("Queued {Count} new tracks from {Instance} to encode", queued, instance.Name);
            }
        _since[instance.Id] = now;
    }

    /// <summary>The files a Sonarr or Radarr instance imported and still has, with the language each was made in.</summary>
    private static async Task<List<(VideoFile File, string? Original)>> Imported(ArrClient client, Instance instance, GeneralSettings settings, List<HistoryEvent> events, CancellationToken ct)
    {
        var files = new List<(VideoFile File, string? Original)>();
        if (instance.App == ArrApp.Sonarr)
        {
            var shows = new Dictionary<int, string?>();
            foreach (var episodeId in events.Select(e => e.EpisodeId).Where(e => e > 0).Distinct())
            {
                var episode = await client.Get<SonarrEpisode>($"episode/{episodeId}", ct);
                if (!episode.HasFile || episode.EpisodeFileId <= 0) continue; // replaced or deleted since
                var f = await client.Get<SonarrEpisodeFile>($"episodefile/{episode.EpisodeFileId}", ct);
                if (!shows.TryGetValue(f.SeriesId, out var original) && settings.RemovalAutoAudio)
                    shows[f.SeriesId] = original = (await client.Get<ShowLanguage>($"series/{f.SeriesId}", ct)).OriginalLanguage?.Name;
                files.Add((new(f.Id, f.SeriesId, f.SeasonNumber, settings.LocalPath(ArrApp.Sonarr, f.Path)), original));
            }
        }
        else
            foreach (var movieId in events.Select(e => e.MovieId).Where(m => m > 0).Distinct())
                if (await client.Get<RadarrMovieIn>($"movie/{movieId}", ct) is { MovieFile: { Id: > 0 } m } movie)
                    files.Add((new(m.Id, movieId, 0, settings.LocalPath(ArrApp.Radarr, m.Path)), movie.OriginalLanguage?.Name));
        return [.. files.DistinctBy(f => f.File.Id)];
    }
    private sealed record ShowLanguage(ArrLanguage? OriginalLanguage = null);

    /// <summary>SUBS-21: queues the removals a file needs. One that can't be read, or where nothing would be left to hear, is left alone.</summary>
    private async Task Clean(HuntarrDb db, Instance instance, GeneralSettings settings, List<(VideoFile File, string? Original)> files, CancellationToken ct)
    {
        var keep = SubtitleFiles.Kept(settings.KeepLanguages);
        List<VideoFile> audio = [], subtitles = [];
        foreach (var (file, original) in files)
            try
            {
                if (file.Path is null || !File.Exists(file.Path))
                {
                    log.LogWarning("{Instance} imported {Path}, but RnHuntarr can't see it, so nothing was removed from it", instance.Name, file.Path);
                    continue;
                }
                var tracks = (await scanner.Details(instance.Id, file, ct)).Tracks;
                if (settings.RemovalAutoAudio && TrackRemover.AudioMayGo(tracks, keep, original, settings.RemovalAutoDub)) audio.Add(file);
                if (settings.RemovalAutoSubtitles && (tracks.Exists(t => t.Type == "subtitle" && SubtitleFiles.Unwanted(t.Language, keep)) || SubtitleFiles.UnwantedBeside(file.Path, keep).Count > 0)) subtitles.Add(file);
            }
            catch (Exception e) when (e is EncodeException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                log.LogWarning("Couldn't read {Path}, so nothing was removed from it: {Error}", file.Path, e.Message);
            }
        var queued = 0;
        foreach (var (kind, some) in new[] { (EncodeJob.Audio, audio), (EncodeJob.Subtitles, subtitles) })
            if (some.Count > 0) queued += await encoder.EnqueueRemovals(db, instance.Id, instance.App, kind, keep, some, ct);
        if (queued > 0) log.LogInformation("Queued {Count} removals of audio or subtitles from what {Instance} imported", queued, instance.Name);
    }

    /// <summary>VENC-12: queues the episode or movie files a Sonarr or Radarr instance imported.</summary>
    private async Task CheckVideo(HuntarrDb db, Instance instance, GeneralSettings settings, List<VideoFile> files, CancellationToken ct)
    {
        var (preset, error) = await VideoEndpoints.Preset(settings, instance.App, handBrake, paths, ct);
        if (preset is null)
        {
            log.LogWarning("{Instance} imported new files, but they can't be encoded now: {Reason}", instance.Name, error);
            return;
        }
        var queued = await encoder.EnqueueVideo(db, instance.Id, instance.App, files, preset, HandBrake.Options(settings), ct);
        if (queued > 0) log.LogInformation("Queued {Count} new files from {Instance} to encode", queued, instance.Name);
    }
}
