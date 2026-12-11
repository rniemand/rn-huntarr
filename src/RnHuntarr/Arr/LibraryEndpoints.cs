using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record SonarrStatistics(int EpisodeFileCount, int EpisodeCount, int TotalEpisodeCount, long SizeOnDisk);
public sealed record SonarrSeason(int SeasonNumber, bool Monitored, SonarrStatistics? Statistics);
public sealed record SonarrSeries(int Id, string Title, int Year, string? Status, string? Network, bool Monitored,
    string? TitleSlug, List<SonarrSeason>? Seasons, SonarrStatistics? Statistics);
public sealed record SonarrEpisode(int Id, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc,
    bool HasFile, bool Monitored);

public sealed record RadarrQualityName(string? Name);
public sealed record RadarrQuality(RadarrQualityName? Quality);
public sealed record RadarrMovieFile(RadarrQuality? Quality);
public sealed record RadarrMovieIn(int Id, string Title, int Year, string? Status, string? Studio, bool Monitored, bool HasFile,
    bool IsAvailable, long SizeOnDisk, RadarrMovieFile? MovieFile);
public sealed record RadarrMovie(int Id, string Title, int Year, string? Status, string? Studio, bool Monitored, bool HasFile,
    bool IsAvailable, long SizeOnDisk, string? Quality);

public sealed record LidarrStatistics(int AlbumCount, int TrackFileCount, int TrackCount, int TotalTrackCount, long SizeOnDisk);
public sealed record LidarrArtist(int Id, string ArtistName, string? Status, bool Monitored, LidarrStatistics? Statistics);
public sealed record LidarrAlbum(int Id, string Title, string? AlbumType, DateTimeOffset? ReleaseDate, bool Monitored,
    LidarrStatistics? Statistics);

/// <summary>LIB-01..06: read-only library pages: a Sonarr instance's shows, seasons and episodes; a Radarr instance's movies;
/// a Lidarr instance's artists and albums.</summary>
public static class LibraryEndpoints
{
    public static void MapLibraryEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: the whole series list in one response, filtered in the browser; page it here if huge libraries make it slow.
        app.MapGet("/api/instances/{id:guid}/series", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            WithApp(ArrApp.Sonarr, id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<SonarrSeries>>("series", ct))
                    .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase).ToList())));

        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/episodes", (Guid id, int seriesId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            WithApp(ArrApp.Sonarr, id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<SonarrEpisode>>($"episode?seriesId={seriesId}", ct))
                    .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList())));

        // shortcut: the whole movie list in one response, filtered in the browser; page it here if huge libraries make it slow.
        app.MapGet("/api/instances/{id:guid}/movies", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            WithApp(ArrApp.Radarr, id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<RadarrMovieIn>>("movie", ct))
                    .Select(m => new RadarrMovie(m.Id, m.Title, m.Year, m.Status, m.Studio, m.Monitored, m.HasFile, m.IsAvailable,
                        m.SizeOnDisk, m.MovieFile?.Quality?.Quality?.Name))
                    .OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList())));

        // shortcut: the whole artist list in one response, filtered in the browser; page it here if huge libraries make it slow.
        app.MapGet("/api/instances/{id:guid}/artists", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            WithApp(ArrApp.Lidarr, id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<LidarrArtist>>("artist", ct))
                    .OrderBy(a => a.ArtistName, StringComparer.OrdinalIgnoreCase).ToList())));

        app.MapGet("/api/instances/{id:guid}/artists/{artistId:int}/albums", (Guid id, int artistId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            WithApp(ArrApp.Lidarr, id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<LidarrAlbum>>($"album?artistId={artistId}", ct))
                    .OrderBy(a => a.ReleaseDate ?? DateTimeOffset.MaxValue).ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase).ToList())));
    }

    private static async Task<IResult> WithApp(ArrApp kind, Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct,
        Func<ArrClient, Task<IResult>> action)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null && i.App == kind, ct)
            is not { } i)
            return Results.NotFound();
        if (i.ApiUrl.Length == 0 || !i.HasApiKey)
            return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
        try
        {
            return await action(arr.Create(i, await db.GeneralSettings.SingleAsync(ct)));
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
