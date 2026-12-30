using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record SongArtist(int Id, string ArtistName, List<string>? Genres = null, LidarrStatistics? Statistics = null);
public sealed record SongAlbum(int Id, string Title, DateTimeOffset? ReleaseDate = null, List<string>? Genres = null);

/// <summary>
/// SONG-02: keeps <see cref="HuntarrDb.Songs"/> equal to what every Lidarr instance has downloaded. Every ten minutes it asks for the
/// artist list and reads only the artists whose files changed since they were last read; each is read again daily, for edited
/// genres and names. What was read is remembered in memory, so a start reads everything once.
/// </summary>
public sealed class SongIndexer(IServiceScopeFactory scopes, ArrClientFactory arr, TimeProvider clock, IConfiguration config,
    BackgroundJobs jobs, ILogger<SongIndexer> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ReadAgain = TimeSpan.FromDays(1);

    private sealed record Seen(string Url, int Files, long Size, DateTimeOffset At);
    private readonly Dictionary<(Guid Instance, int Artist), Seen> _seen = [];
    private readonly HashSet<(Guid Instance, int Artist)> _failed = [];
    private readonly HashSet<Guid> _failing = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // As HEALTH_BACKGROUND: the test host turns this off, so its fake Lidarr sees no unasked calls.
        if (!config.GetValue("SONGS_BACKGROUND", true)) return;
        while (!ct.IsCancellationRequested)
        {
            try { await jobs.Run(BackgroundJobs.Songs, () => Check(ct), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Recording song information failed"); }
            try { await jobs.Wait(BackgroundJobs.Songs, Interval, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task Check(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        var settings = await db.GeneralSettings.AsNoTracking().SingleAsync(ct);
        var instances = await db.Instances.AsNoTracking().Where(i => i.App == ArrApp.Lidarr && i.DeletedAt == null).ToListAsync(ct);
        var live = instances.Select(i => i.Id).ToList();
        await db.Songs.Where(s => !live.Contains(s.InstanceId)).ExecuteDeleteAsync(ct);
        await db.SongLoudness.Where(l => !live.Contains(l.InstanceId)).ExecuteDeleteAsync(ct);
        foreach (var instance in instances.Where(i => i.ApiUrl != "" && i.ApiKey != ""))
        {
            try
            {
                var (read, failed) = await Check(instance, arr.Create(instance, settings), ct);
                if (read > 0) log.LogInformation("Recorded the songs of {Artists} artists from {Instance}", read, instance.Name);
                if (failed is not null) throw failed;
                if (_failing.Remove(instance.Id)) log.LogInformation("Reading {Instance}'s songs works again", instance.Name);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                jobs.Problem(BackgroundJobs.Songs, $"{instance.Name}: {ArrErrors.Describe(e, ArrApp.Lidarr)}");
                if (_failing.Add(instance.Id)) // once per outage, not every pass
                    log.LogWarning(e, "Couldn't read all of {Instance}'s songs, trying again every {Minutes} minutes: {Error}", instance.Name,
                        Interval.TotalMinutes, ArrErrors.Describe(e, ArrApp.Lidarr));
            }
        }
    }

    /// <summary>How many artists were read, and why one couldn't be, if any.</summary>
    private async Task<(int Read, Exception? Failed)> Check(Instance instance, ArrClient client, CancellationToken ct)
    {
        var artists = (await client.Get<List<SongArtist>>("artist", ct)).Where(a => a.Statistics?.TrackFileCount > 0).ToList();
        await Write(async db =>
        {
            var known = await db.Songs.Where(s => s.InstanceId == instance.Id).Select(s => s.ArtistId).Distinct().ToListAsync(ct);
            foreach (var gone in known.Except(artists.Select(a => a.Id)))
                await db.Songs.Where(s => s.InstanceId == instance.Id && s.ArtistId == gone).ExecuteDeleteAsync(ct);
        });
        var now = clock.GetUtcNow();
        var due = artists.Where(a => !(_seen.GetValueOrDefault((instance.Id, a.Id)) is { } s && s.Url == instance.ApiUrl
            && s.Files == a.Statistics!.TrackFileCount && s.Size == a.Statistics.SizeOnDisk && now - s.At < ReadAgain));
        var (read, inARow) = (0, 0);
        Exception? failed = null;
        // One at a time, to go easy on Lidarr. Those that failed last time go last, so they can't keep the others from being read.
        foreach (var artist in due.OrderBy(a => _failed.Contains((instance.Id, a.Id))).ToList())
        {
            var key = (instance.Id, artist.Id);
            try
            {
                await Read(instance.Id, client, artist, ct);
                _seen[key] = new(instance.ApiUrl, artist.Statistics!.TrackFileCount, artist.Statistics.SizeOnDisk, now);
                _failed.Remove(key);
                (read, inARow) = (read + 1, 0);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                failed = e;
                _failed.Add(key);
                if (++inARow == 3) break; // Lidarr is down, not one artist odd: don't wait for a timeout per artist
            }
        }
        return (read, failed);
    }

    private async Task Read(Guid id, ArrClient client, SongArtist artist, CancellationToken ct)
    {
        var tracks = (await client.Get<List<LidarrTrack>>($"track?artistId={artist.Id}", ct)).Where(t => t.HasFile).DistinctBy(t => t.Id).ToList();
        var albums = (await client.Get<List<SongAlbum>>($"album?artistId={artist.Id}", ct)).ToDictionary(a => a.Id);
        await Write(async db =>
        {
            var old = await db.Songs.Where(s => s.InstanceId == id && s.ArtistId == artist.Id).ToDictionaryAsync(s => s.TrackId, ct);
            // A track that moved here from another artist (or the instance now points at another Lidarr) is still recorded there.
            foreach (var batch in tracks.Select(t => t.Id).Where(t => !old.ContainsKey(t)).Chunk(500))
            {
                var ids = batch.ToList();
                await db.Songs.Where(s => s.InstanceId == id && s.ArtistId != artist.Id && ids.Contains(s.TrackId)).ExecuteDeleteAsync(ct);
            }
            foreach (var t in tracks)
            {
                if (!old.Remove(t.Id, out var song)) db.Songs.Add(song = new Song { InstanceId = id, TrackId = t.Id, ArtistId = artist.Id });
                var album = albums.GetValueOrDefault(t.AlbumId);
                (song.AlbumId, song.Title, song.Artist, song.Album) = (t.AlbumId, t.Title ?? "", artist.ArtistName, album?.Title ?? "");
                song.Genres = Joined(album?.Genres) is { Length: > 0 } own ? own : Joined(artist.Genres);
                song.DurationMs = t.Duration;
                song.Year = album?.ReleaseDate is { Year: > 1 } released ? released.Year : null; // 0001 is Lidarr's "unknown"
            }
            db.Songs.RemoveRange(old.Values); // no file any more
            await db.SaveChangesAsync(ct);
        });
    }

    private static string Joined(List<string>? genres)
    {
        var names = (genres ?? []).Select(g => g.Replace('|', ' ').Trim()).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 0 ? "" : $"|{string.Join('|', names)}|";
    }

    /// <summary>A context per write: thousands of tracked songs, or one that couldn't be saved, don't carry over to the next artist.</summary>
    private async Task Write(Func<HuntarrDb, Task> write)
    {
        using var scope = scopes.CreateScope();
        await write(scope.ServiceProvider.GetRequiredService<HuntarrDb>());
    }
}
