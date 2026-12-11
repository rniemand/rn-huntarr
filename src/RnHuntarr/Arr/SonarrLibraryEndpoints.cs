using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

public sealed record SonarrStatistics(int EpisodeFileCount, int EpisodeCount, int TotalEpisodeCount, long SizeOnDisk);
public sealed record SonarrSeason(int SeasonNumber, bool Monitored, SonarrStatistics? Statistics);
public sealed record SonarrSeries(int Id, string Title, int Year, string? Status, string? Network, bool Monitored,
    string? TitleSlug, List<SonarrSeason>? Seasons, SonarrStatistics? Statistics);
public sealed record SonarrEpisode(int Id, int SeasonNumber, int EpisodeNumber, string? Title, DateTimeOffset? AirDateUtc,
    bool HasFile, bool Monitored);

/// <summary>LIB-01/02: a Sonarr instance's shows, seasons and episodes, for the read-only library page.</summary>
public static class SonarrLibraryEndpoints
{
    public static void MapSonarrLibraryEndpoints(this IEndpointRouteBuilder app)
    {
        // shortcut: the whole series list in one response, filtered in the browser; page it here if huge libraries make it slow.
        app.MapGet("/api/instances/{id:guid}/series", (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            WithSonarr(id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<SonarrSeries>>("series", ct))
                    .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase).ToList())));

        app.MapGet("/api/instances/{id:guid}/series/{seriesId:int}/episodes", (Guid id, int seriesId, HuntarrDb db, ArrClientFactory arr,
                CancellationToken ct) =>
            WithSonarr(id, db, arr, ct, async client =>
                Results.Ok((await client.Get<List<SonarrEpisode>>($"episode?seriesId={seriesId}", ct))
                    .OrderBy(e => e.SeasonNumber).ThenBy(e => e.EpisodeNumber).ToList())));
    }

    private static async Task<IResult> WithSonarr(Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct,
        Func<ArrClient, Task<IResult>> action)
    {
        if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null && i.App == ArrApp.Sonarr, ct)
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
