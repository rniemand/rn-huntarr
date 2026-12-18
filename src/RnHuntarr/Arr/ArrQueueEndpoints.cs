using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;

namespace RnHuntarr.Arr;

/// <summary>QUEUE-01: one item of an *arr's download queue, with why it is stuck when it is (import blocked, failed, ...).</summary>
public sealed record ArrQueueItem(int Id, string Title, string? Status, string? State, string? TrackedStatus, List<string> Messages,
    long Size, long SizeLeft, string? TimeLeft, string? DownloadClient, string? Protocol);

/// <summary><paramref name="Total"/> is the whole queue; <paramref name="Items"/> its first <see cref="ArrQueueEndpoints.PageSize"/>.</summary>
public sealed record ArrQueueResult(int Total, List<ArrQueueItem> Items);

/// <summary>QUEUE-01: an instance's download queue (<c>/api/{v}/queue</c>), listed and deleted from, for the Home card's Overview tab.</summary>
public static class ArrQueueEndpoints
{
    public const int PageSize = 50;

    private sealed record Message(string? Title, List<string>? Messages);
    private sealed record QueueRecord(int Id, string? Title, long Size, long Sizeleft, string? Timeleft, string? Status,
        string? TrackedDownloadStatus, string? TrackedDownloadState, List<Message>? StatusMessages, string? ErrorMessage,
        string? Protocol, string? DownloadClient);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapArrQueueEndpoints(this IEndpointRouteBuilder app)
    {
        // Removes the download from its client too, with its files. Not blocklisted, so the *arr may grab the release again.
        app.MapDelete("/api/instances/{id:guid}/arr-queue/{itemId:int}", (Guid id, int itemId, HuntarrDb db, ArrClientFactory arr, CancellationToken ct) =>
            LibraryEndpoints.With(null, id, db, arr, ct, async (client, _) =>
            {
                try { await client.Delete($"queue/{itemId}?removeFromClient=true&blocklist=false", ct); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { } // already gone, e.g. just imported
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
                // The same query as the queue count (GetQueueSize), so the list matches the tab's number.
                var json = await arr.Create(i, await db.GeneralSettings.SingleAsync(ct)).Get<JsonElement>($"queue?page=1&pageSize={PageSize}", ct);
                var (total, records) = json.ValueKind == JsonValueKind.Array // the v1 list shape
                    ? (json.GetArrayLength(), json.Deserialize<List<QueueRecord>>(Json) ?? [])
                    : (json.GetProperty("totalRecords").GetInt32(), json.GetProperty("records").Deserialize<List<QueueRecord>>(Json) ?? []);
                return Results.Ok(new ArrQueueResult(total, records.Select(r => new ArrQueueItem(r.Id, r.Title ?? "", r.Status, r.TrackedDownloadState,
                    r.TrackedDownloadStatus, Messages(r), r.Size, r.Sizeleft, r.Timeleft, r.DownloadClient, r.Protocol)).ToList()));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = ArrErrors.Describe(e, i.App) }, statusCode: StatusCodes.Status502BadGateway);
            }
        });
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
