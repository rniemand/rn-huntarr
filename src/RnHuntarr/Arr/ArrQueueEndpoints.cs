using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>QUEUE-01: one item of an *arr's download queue, with why it is stuck when it is (import blocked, failed, ...).
/// HOME-13: Known: the *arr has matched it to its library; DownloadId: for its manual import.
/// HOME-20: the show, movie or artist it is for, and the season or album. LIB-87: Sonarr's episode.</summary>
public sealed record ArrQueueItem(int Id, string Title, string? Status, string? State, string? TrackedStatus, List<string> Messages,
    long Size, long SizeLeft, string? TimeLeft, string? DownloadClient, string? Protocol, bool Known, string? DownloadId, int? MediaId, int? PartId, int? EpisodeId);

/// <summary><paramref name="Total"/> is the whole queue; <paramref name="Items"/> its first <see cref="ArrQueueEndpoints.PageSize"/>.</summary>
public sealed record ArrQueueResult(int Total, List<ArrQueueItem> Items);

/// <summary>HOME-12: whether the *arr looks for another release after one is blocked: <c>yes</c>, <c>no</c> (its Redownload Failed setting is off),
/// <c>unless_picked</c> (not for a release picked by hand) or <c>unknown</c> (its settings couldn't be read).</summary>
public sealed record QueueBlocked(string Search);

/// <summary>HOME-28: a release the *arr won't download again. For: the show, movie or artist it was for.</summary>
public sealed record BlockedRelease(int Id, string Title, string? For, DateTimeOffset? Date, string? Indexer, string? Reason);
public sealed record BlockedPage(int Total, List<BlockedRelease> Items);

/// <summary>QUEUE-01: an instance's download queue (<c>/api/{v}/queue</c>), listed and deleted from, for the Home card's Overview tab.</summary>
public static class ArrQueueEndpoints
{
    public const int BlockedPageSize = 20;
    public const int PageSize = 1000; // HOME-21: in effect all of it; the page shows 50 at a time

    private sealed record Message(string? Title, List<string>? Messages);
    private sealed record QueueRecord(int Id, string? Title, long Size, long Sizeleft, string? Timeleft, string? Status,
        string? TrackedDownloadStatus, string? TrackedDownloadState, List<Message>? StatusMessages, string? ErrorMessage,
        string? Protocol, string? DownloadClient, string? DownloadId, int? SeriesId, int? MovieId, int? ArtistId, int? SeasonNumber, int? AlbumId, int? EpisodeId);

    private sealed record BlockedRecord(int Id, string? SourceTitle, DateTimeOffset? Date, string? Indexer, string? Message, Named? Series, Named? Movie, Named? Artist);
    private sealed record Named(string? Title, string? ArtistName);
    private sealed record BlockedRecords(int TotalRecords, List<BlockedRecord>? Records);

    // Absent in versions from before the setting for interactive searches.
    private sealed record DownloadClientConfig(bool AutoRedownloadFailed, bool AutoRedownloadFailedFromInteractiveSearch = true);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapArrQueueEndpoints(this IEndpointRouteBuilder app)
    {
        // Removes the download from its client too, with its files. HOME-12: block puts the release on the *arr's blocklist, so it isn't
        // grabbed again, and search leaves the *arr to look for another, which it does by itself for a failed download.
        app.MapDelete("/api/instances/{id:guid}/arr-queue/{itemId:int}", (Guid id, int itemId, bool? block, bool? search, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, _) =>
            {
                var options = block == true ? $"blocklist=true&skipRedownload={(search == true ? "false" : "true")}" : "blocklist=false";
                try { await client.Delete($"queue/{itemId}?removeFromClient=true&{options}", ct); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
                {
                    // already gone, e.g. just imported; then nothing was blocked, which the person asked for
                    return block == true
                        ? Results.Json(new { error = "This download has already left the queue, so it wasn't blocked." }, statusCode: StatusCodes.Status409Conflict)
                        : Results.NoContent();
                }
                return block == true && search == true ? Results.Ok(new QueueBlocked(await Searches(client, ct))) : Results.NoContent();
            }));

        // HOME-28: the *arr's blocklist, the newest first.
        app.MapGet("/api/instances/{id:guid}/blocklist", (Guid id, int? page, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, _) =>
            {
                var read = await client.Get<BlockedRecords>($"blocklist?page={Math.Max(1, page ?? 1)}&pageSize={BlockedPageSize}&sortKey=date&sortDirection=descending", ct);
                return Results.Ok(new BlockedPage(read.TotalRecords, [.. (read.Records ?? []).Select(r => new BlockedRelease(r.Id, r.SourceTitle ?? "",
                    r.Series?.Title ?? r.Movie?.Title ?? r.Artist?.ArtistName, r.Date, r.Indexer, r.Message))]));
            }));
        app.MapDelete("/api/instances/{id:guid}/blocklist/{itemId:int}", (Guid id, int itemId, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, _) =>
            {
                try { await client.Delete($"blocklist/{itemId}", ct); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // unblocked already
                return Results.NoContent();
            }));

        app.MapGet("/api/instances/{id:guid}/arr-queue", async (Guid id, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
        {
            if (await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.DeletedAt == null, ct) is not { } i)
                return Results.NotFound();
            if (i.ApiUrl.Length == 0 || !i.HasApiKey)
                return Results.Json(new { error = "This instance has no URL or API key set." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                // HOME-13: with the downloads it can't match to its library, which the queue count (GetQueueSize) leaves out: they are stuck too.
                var unknown = i.App switch
                {
                    ArrApp.Sonarr => "&includeUnknownSeriesItems=true", ArrApp.Radarr => "&includeUnknownMovieItems=true",
                    ArrApp.Lidarr => "&includeUnknownArtistItems=true", _ => "",
                };
                var json = await arr.Create(i, await db.GeneralSettings.SingleAsync(ct)).Get<JsonElement>($"queue?page=1&pageSize={PageSize}{unknown}", ct);
                var (total, records) = json.ValueKind == JsonValueKind.Array // the v1 list shape
                    ? (json.GetArrayLength(), json.Deserialize<List<QueueRecord>>(Json) ?? [])
                    : (json.GetProperty("totalRecords").GetInt32(), json.GetProperty("records").Deserialize<List<QueueRecord>>(Json) ?? []);
                return Results.Ok(new ArrQueueResult(total, records.Select(r => new ArrQueueItem(r.Id, r.Title ?? "", r.Status, r.TrackedDownloadState,
                    r.TrackedDownloadStatus, Messages(r), r.Size, r.Sizeleft, r.Timeleft, r.DownloadClient, r.Protocol,
                    (r.SeriesId ?? r.MovieId ?? r.ArtistId) is > 0, r.DownloadId,
                    r.SeriesId ?? r.MovieId ?? r.ArtistId, r.SeasonNumber ?? r.AlbumId, r.EpisodeId)).ToList()));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });
    }

    /// <summary>REQ-09: how far a download is; MediaId: the show, movie or artist. A season pack has a row for each episode.</summary>
    internal sealed record Coming(int MediaId, int Season, string Download, long Size, long Left, TimeSpan? Time, int AlbumId = 0);
    internal static async Task<List<Coming>> Downloads(ArrClient client, CancellationToken ct)
    {
        var json = await client.Get<JsonElement>($"queue?page=1&pageSize={PageSize}", ct);
        var records = (json.ValueKind == JsonValueKind.Array ? json : json.GetProperty("records")).Deserialize<List<QueueRecord>>(Json) ?? [];
        return [.. records.Select(r => new Coming(r.SeriesId ?? r.MovieId ?? r.ArtistId ?? 0, r.SeasonNumber ?? 0, r.DownloadId ?? $"{r.Id}", r.Size, r.Sizeleft,
            TimeSpan.TryParse(r.Timeleft, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null, r.AlbumId ?? 0))];
    }

    private static async Task<string> Searches(ArrClient client, CancellationToken ct)
    {
        try
        {
            var config = await client.Get<DownloadClientConfig>("config/downloadclient", ct);
            return !config.AutoRedownloadFailed ? "no" : config.AutoRedownloadFailedFromInteractiveSearch ? "yes" : "unless_picked";
        }
        catch (Exception) when (!ct.IsCancellationRequested) // the download is gone and blocked by now, so this is no failure
        {
            return "unknown";
        }
    }

    /// <summary>The *arr's reasons, flattened: its error, then each status message (a title, e.g. the file, and its lines).</summary>
    private static List<string> Messages(QueueRecord r)
    {
        var all = new List<string?> { r.ErrorMessage };
        foreach (var m in r.StatusMessages ?? [])
        {
            var prefix = m.Title is { Length: > 0 } t && t != r.Title ? $"{t}: " : "";
            if (m.Messages is { Count: > 0 } lines) all.AddRange(lines.Select(l => prefix + l));
            else all.Add(m.Title);
        }
        return all.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).Distinct().ToList();
    }
}
